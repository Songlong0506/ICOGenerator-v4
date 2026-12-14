using ICOGenerator.Application.Agents;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Domain.Enums;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using ICOGenerator.Tests;

namespace ICOGenerator.Tests.Agents;

// Trang quản trị "checklist BA học được": nội dung này được nạp vào prompt ở MỌI lượt chat của các dự án
// cùng PHÒNG BAN, nên ba điều phải đúng — nhìn thấy được (kèm VÌ SAO rút ra + dự án nguồn), TẮT được từng
// mục, và mục đã tắt phải nằm lại làm danh sách cấm chứ không biến mất.
public class LearnedChecklistTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly Guid _baId = Guid.NewGuid();
    private readonly Guid _hrProjectId = Guid.NewGuid();
    private readonly Guid _commonItemId = Guid.NewGuid();
    private readonly Guid _deptItemId = Guid.NewGuid();
    private const string DeptCode = "50100";
    private const string SubUnitCode = "50101";

    public LearnedChecklistTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;

        using var db = NewDb();
        db.Database.EnsureCreated();
        var model = new AiModel { Id = Guid.NewGuid(), ModelId = "test" };
        db.AiModels.Add(model);
        db.Agents.Add(new Agent { Id = _baId, RoleKey = AgentRoleKey.BusinessAnalyst, AiModelId = model.Id });
        // Dự án gắn orgUnit CON; bucket của nó là department cha — trang quản trị hiển thị TÊN phòng đó.
        db.OrgUnits.Add(new OrgUnit { Id = Guid.NewGuid(), OrgUnitCode = DeptCode, DisplayName = "HcP/HRL", TypeOrganize = "A" });
        db.OrgUnits.Add(new OrgUnit { Id = Guid.NewGuid(), OrgUnitCode = SubUnitCode, DisplayName = "HcP/HRL1", TargetResponsible = DeptCode });
        db.Projects.Add(new Project { Id = _hrProjectId, Name = "Nghỉ phép HR", OrgUnitCode = SubUnitCode });

        db.AgentChecklistItems.Add(new AgentChecklistItem
        {
            Id = _commonItemId,
            AgentId = _baId,
            DepartmentCode = null,
            Text = "Hỏi kỹ vòng đời dữ liệu cũ.",
            SourceKind = ChecklistItemSource.Conversation
        });
        db.AgentChecklistItems.Add(new AgentChecklistItem
        {
            Id = _deptItemId,
            AgentId = _baId,
            DepartmentCode = DeptCode,
            Text = "Hỏi ai duyệt khi quản lý trực tiếp nghỉ.",
            Rationale = "Người dùng tự nêu người duyệt thay, BA chưa hỏi tới trường hợp người duyệt vắng mặt.",
            Evidence = "sếp em nghỉ thì ai duyệt?",
            SourceKind = ChecklistItemSource.Conversation,
            SourceProjectId = _hrProjectId
        });
        db.AgentChecklistItems.Add(new AgentChecklistItem
        {
            AgentId = _baId,
            DepartmentCode = DeptCode,
            Text = "Hỏi cách cộng ngày phép tồn.",
            SourceKind = ChecklistItemSource.PocFeedback,
            SourceProjectId = _hrProjectId,
            Status = ChecklistItemStatus.DisabledByUser
        });
        db.SaveChanges();
    }

    [Fact]
    public async Task Query_GroupsIntoBuckets_WithReasonAndSource()
    {
        await using var db = NewDb();
        var buckets = await new GetLearnedChecklistQuery(db, TestOrgChart.NewProvider(db)).ExecuteAsync(AgentRoleKey.BusinessAnalyst);

        Assert.Equal(2, buckets.Count);
        Assert.Null(buckets[0].DepartmentCode); // bucket chung luôn đứng đầu.

        var dept = buckets.Single(b => b.DepartmentCode == DeptCode);
        // Nhãn hiển thị là TÊN phòng tra từ OrgUnits, không phải mã trần.
        Assert.Equal("HcP/HRL", dept.DepartmentLabel);
        Assert.Equal(2, dept.Items.Count);
        Assert.Equal(1, dept.ActiveCount); // mục đã tắt vẫn hiện, chỉ không tính là đang dùng.

        var item = dept.Items.Single(i => i.Id == _deptItemId);
        Assert.StartsWith("Người dùng tự nêu", item.Rationale);
        Assert.Equal("sếp em nghỉ thì ai duyệt?", item.Evidence);
        // Truy nguồn tới ĐÚNG dự án đã sinh ra bài học, không phải "mọi dự án cùng phòng ban".
        Assert.Equal("Nghỉ phép HR", item.SourceProjectName);
        Assert.Equal("Nghỉ phép HR", Assert.Single(dept.Sources).Name);
    }

    // Bài học đã rút ra là tài sản dùng chung cho mọi dự án SAU — xóa dự án nguồn chỉ được làm mất đường
    // truy nguồn, không được làm mất bài học (FK SetNull).
    [Fact]
    public async Task Query_KeepsLessonAfterSourceProjectDeleted()
    {
        await using (var seed = NewDb())
        {
            seed.Projects.Remove(await seed.Projects.SingleAsync(p => p.Id == _hrProjectId));
            await seed.SaveChangesAsync();
        }

        await using var db = NewDb();
        var dept = (await new GetLearnedChecklistQuery(db, TestOrgChart.NewProvider(db)).ExecuteAsync(AgentRoleKey.BusinessAnalyst))
            .Single(b => b.DepartmentCode == DeptCode);

        var item = dept.Items.Single(i => i.Id == _deptItemId);
        Assert.Null(item.SourceProjectId);
        Assert.Null(item.SourceProjectName);
        Assert.StartsWith("Người dùng tự nêu", item.Rationale); // lý do vẫn còn để phán đoán.
        Assert.Empty(dept.Sources);
    }

    [Fact]
    public async Task Save_UnticksItem_DisablesIt_ButKeepsItAsBlocklist()
    {
        await using var db = NewDb();
        var result = await NewSave(db).ExecuteAsync(AgentRoleKey.BusinessAnalyst, DeptCode, new[]
        {
            new ChecklistItemInput { Id = _deptItemId, Text = "Hỏi ai duyệt khi quản lý trực tiếp nghỉ.", Enabled = false }
        });

        Assert.Equal(SaveLearnedChecklistResult.Ok, result);
        var saved = await NewDb().AgentChecklistItems.SingleAsync(x => x.Id == _deptItemId);
        Assert.Equal(ChecklistItemStatus.DisabledByUser, saved.Status);
        Assert.Equal("Hỏi ai duyệt khi quản lý trực tiếp nghỉ.", saved.Text); // vẫn còn nguyên để chặn học lại.
    }

    [Fact]
    public async Task Save_EditsTextInPlace_AndReEnables()
    {
        var disabledId = await NewDb().AgentChecklistItems
            .Where(x => x.Status == ChecklistItemStatus.DisabledByUser)
            .Select(x => x.Id)
            .SingleAsync();

        await using var db = NewDb();
        await NewSave(db).ExecuteAsync(AgentRoleKey.BusinessAnalyst, DeptCode, new[]
        {
            new ChecklistItemInput { Id = disabledId, Text = "  Hỏi cách cộng dồn ngày phép tồn cuối năm.  ", Enabled = true }
        });

        var saved = await NewDb().AgentChecklistItems.SingleAsync(x => x.Id == disabledId);
        Assert.Equal("Hỏi cách cộng dồn ngày phép tồn cuối năm.", saved.Text);
        Assert.Equal(ChecklistItemStatus.Active, saved.Status);
    }

    [Fact]
    public async Task Save_EmptyText_KeepsPreviousWording()
    {
        await using var db = NewDb();
        await NewSave(db).ExecuteAsync(AgentRoleKey.BusinessAnalyst, null, new[]
        {
            new ChecklistItemInput { Id = _commonItemId, Text = "   ", Enabled = true }
        });

        var saved = await NewDb().AgentChecklistItems.SingleAsync(x => x.Id == _commonItemId);
        Assert.Equal("Hỏi kỹ vòng đời dữ liệu cũ.", saved.Text);
    }

    [Fact]
    public async Task Save_IgnoresItemsOfAnotherBucket()
    {
        await using var db = NewDb();
        // Id của bucket chung gửi kèm form của bucket miền ⇒ không được đụng tới.
        await NewSave(db).ExecuteAsync(AgentRoleKey.BusinessAnalyst, DeptCode, new[]
        {
            new ChecklistItemInput { Id = _commonItemId, Text = "cố sửa xuyên bucket", Enabled = false }
        });

        var untouched = await NewDb().AgentChecklistItems.SingleAsync(x => x.Id == _commonItemId);
        Assert.Equal("Hỏi kỹ vòng đời dữ liệu cũ.", untouched.Text);
        Assert.Equal(ChecklistItemStatus.Active, untouched.Status);
    }

    [Fact]
    public async Task DisableBucket_TurnsOffEveryItem_WithoutDeleting()
    {
        await using var db = NewDb();
        await new DisableLearnedChecklistBucketUseCase(db).ExecuteAsync(AgentRoleKey.BusinessAnalyst, DeptCode);

        var items = await NewDb().AgentChecklistItems.Where(x => x.DepartmentCode == DeptCode).ToListAsync();
        Assert.Equal(2, items.Count);
        Assert.All(items, x => Assert.Equal(ChecklistItemStatus.DisabledByUser, x.Status));
    }

    [Fact]
    public async Task Delete_RemovesItemEntirely()
    {
        await using var db = NewDb();
        await new DeleteLearnedChecklistItemUseCase(db).ExecuteAsync(AgentRoleKey.BusinessAnalyst, _deptItemId);

        Assert.False(await NewDb().AgentChecklistItems.AnyAsync(x => x.Id == _deptItemId));
    }

    [Fact]
    public async Task Save_WithoutBaAgent_ReportsNotConfigured()
    {
        await using (var clean = NewDb())
        {
            clean.AgentChecklistItems.RemoveRange(clean.AgentChecklistItems);
            clean.Agents.RemoveRange(clean.Agents);
            await clean.SaveChangesAsync();
        }

        await using var db = NewDb();
        Assert.Equal(SaveLearnedChecklistResult.AgentNotConfigured, await NewSave(db).ExecuteAsync(AgentRoleKey.BusinessAnalyst, null, Array.Empty<ChecklistItemInput>()));
    }

    // Mục do HỆ THỐNG cất đi / đang chờ hiện trên form KHÔNG tick. Trước đây bấm Lưu là mọi ô không tick
    // thành "người dùng tắt" — tức bị đẩy vào danh sách cấm dù chưa ai bác bỏ chúng.
    [Theory]
    [InlineData(ChecklistItemStatus.DisabledByOverflow)]
    [InlineData(ChecklistItemStatus.Pending)]
    [InlineData(ChecklistItemStatus.Merged)]
    public async Task Save_UntickedItemSetAsideBySystem_KeepsItsStatus(ChecklistItemStatus status)
    {
        var id = await AddItemAsync("Mục hệ thống cất đi.", status);

        await using var db = NewDb();
        await NewSave(db).ExecuteAsync(AgentRoleKey.BusinessAnalyst, null, new[]
        {
            new ChecklistItemInput { Id = id, Text = "Mục hệ thống cất đi.", Enabled = false }
        });

        Assert.Equal(status, (await NewDb().AgentChecklistItems.SingleAsync(x => x.Id == id)).Status);
    }

    [Fact]
    public async Task Save_TickingPendingItem_AppliesItNow()
    {
        var id = await AddItemAsync("Mục đang chờ.", ChecklistItemStatus.Pending);

        await using var db = NewDb();
        await NewSave(db).ExecuteAsync(AgentRoleKey.BusinessAnalyst, null, new[]
        {
            new ChecklistItemInput { Id = id, Text = "Mục đang chờ.", Enabled = true }
        });

        Assert.Equal(ChecklistItemStatus.Active, (await NewDb().AgentChecklistItems.SingleAsync(x => x.Id == id)).Status);
    }

    [Fact]
    public async Task Block_PendingItem_MovesItToBlocklist()
    {
        var id = await AddItemAsync("Mục đang chờ mà sai.", ChecklistItemStatus.Pending);

        await using var db = NewDb();
        await new BlockLearnedChecklistItemUseCase(db).ExecuteAsync(AgentRoleKey.BusinessAnalyst, id);

        Assert.Equal(ChecklistItemStatus.DisabledByUser, (await NewDb().AgentChecklistItems.SingleAsync(x => x.Id == id)).Status);
    }

    // Chạy lâu ngày, mục do hệ thống cất đi lên tới hàng nghìn: trang chỉ nạp vài chục mục gần nhất nhưng
    // vẫn đếm đủ, và xếp chúng SAU mọi mục còn cần người đọc.
    [Fact]
    public async Task Query_CapsSetAsideItems_AndOrdersThemLast()
    {
        for (var i = 0; i < GetLearnedChecklistQuery.MaxSetAsideShown + 10; i++)
            await AddItemAsync($"Mục bị đẩy ra {i}.", ChecklistItemStatus.DisabledByOverflow);

        await using var db = NewDb();
        var common = (await new GetLearnedChecklistQuery(db, TestOrgChart.NewProvider(db)).ExecuteAsync(AgentRoleKey.BusinessAnalyst))
            .Single(b => b.DepartmentCode == null);

        Assert.Equal(GetLearnedChecklistQuery.MaxSetAsideShown + 10, common.SetAsideCount);
        Assert.Equal(GetLearnedChecklistQuery.MaxSetAsideShown, common.Items.Count(i => i.IsSetAside));
        Assert.Equal(_commonItemId, common.Items[0].Id);
        Assert.All(common.Items.Skip(1), i => Assert.True(i.IsSetAside));
    }

    [Fact]
    public async Task Query_ShowsEveryProjectThatHitTheLesson()
    {
        var otherProject = Guid.NewGuid();
        await using (var seed = NewDb())
        {
            seed.Projects.Add(new Project { Id = otherProject, Name = "Đặt phòng họp" });
            var item = await seed.AgentChecklistItems.SingleAsync(x => x.Id == _deptItemId);
            item.ProjectCount = 2;
            seed.AgentChecklistSightings.AddRange(
                new AgentChecklistSighting { ItemId = _deptItemId, ProjectId = _hrProjectId },
                new AgentChecklistSighting { ItemId = _deptItemId, ProjectId = otherProject });
            await seed.SaveChangesAsync();
        }

        await using var db = NewDb();
        var dept = (await new GetLearnedChecklistQuery(db, TestOrgChart.NewProvider(db)).ExecuteAsync(AgentRoleKey.BusinessAnalyst))
            .Single(b => b.DepartmentCode == DeptCode);

        var vm = dept.Items.Single(i => i.Id == _deptItemId);
        Assert.Equal(2, vm.ProjectCount);
        Assert.Equal(new[] { "Nghỉ phép HR", "Đặt phòng họp" }.OrderBy(x => x), vm.SeenIn.Select(p => p.Name).OrderBy(x => x));
        Assert.Equal(2, dept.Sources.Count);
    }

    private async Task<Guid> AddItemAsync(string text, ChecklistItemStatus status)
    {
        await using var db = NewDb();
        var item = new AgentChecklistItem { AgentId = _baId, Text = text, Status = status };
        db.AgentChecklistItems.Add(item);
        await db.SaveChangesAsync();
        return item.Id;
    }

    private static SaveLearnedChecklistUseCase NewSave(AppDbContext db) => new(db);

    private AppDbContext NewDb() => new(_options, new PassthroughApiKeyProtector());

    public void Dispose() => _connection.Dispose();
}
