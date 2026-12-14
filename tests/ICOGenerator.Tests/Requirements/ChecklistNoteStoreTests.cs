using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Requirements;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using ICOGenerator.Tests;
using ICOGenerator.Services.Learning;

namespace ICOGenerator.Tests.Requirements;

// Kho "checklist học được" theo từng mục. Các test chốt đúng những luật khiến kho này khác blob text cũ:
// chỉ mục ĐANG DÙNG đi vào prompt (lý do/bằng chứng thì không), bài học người dùng đã tắt KHÔNG được học
// lại, bucket phòng ban không rò sang dự án của phòng khác, và trần số mục được thực thi công khai (tắt
// chứ không xóa) thay vì nhờ LLM âm thầm bỏ bớt.
public class ChecklistNoteStoreTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly Agent _ba = new() { Id = Guid.NewGuid(), RoleKey = AgentRoleKey.BusinessAnalyst };
    private const string DeptCode = "50100";

    public ChecklistNoteStoreTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;

        using var db = NewDb();
        db.Database.EnsureCreated();
        var model = new AiModel { Id = Guid.NewGuid(), ModelId = "test" };
        db.AiModels.Add(model);
        _ba.AiModelId = model.Id;
        db.Agents.Add(_ba);
        db.OrgUnits.Add(new OrgUnit { Id = Guid.NewGuid(), OrgUnitCode = DeptCode, DisplayName = "HcP/HRL", TypeOrganize = "A" });
        db.SaveChanges();
    }

    [Fact]
    public async Task BuildForChat_TakesActiveItemsOfCommonAndDepartmentBucketOnly()
    {
        await SeedItemsAsync(
            (null, "Mục chung đang dùng.", ChecklistItemStatus.Active),
            (null, "Mục chung đã tắt.", ChecklistItemStatus.DisabledByUser),
            (DeptCode, "Mục của phòng này đang dùng.", ChecklistItemStatus.Active),
            ("50200", "Mục của phòng khác.", ChecklistItemStatus.Active));

        await using var db = NewDb();
        var prompt = await new ChecklistNoteStore(db, TestOrgChart.NewProvider(db)).BuildForChatAsync(_ba, DeptCode);

        Assert.Contains("- Mục chung đang dùng.", prompt);
        Assert.Contains("- Mục của phòng này đang dùng.", prompt);
        // Tiêu đề khối gọi TÊN phòng chứ không phải mã trần.
        Assert.Contains("HcP/HRL", prompt);
        Assert.DoesNotContain("đã tắt", prompt);
        Assert.DoesNotContain("phòng khác", prompt);
    }

    // Lý do và bằng chứng chỉ để người quản trị đọc: nhồi chúng vào prompt là bắt MỌI lượt chat của mọi
    // dự án cùng bucket trả token cho phần BA không dùng.
    [Fact]
    public async Task BuildForChat_NeverLeaksRationaleOrEvidence()
    {
        await using (var seed = NewDb())
        {
            seed.AgentChecklistItems.Add(new AgentChecklistItem
            {
                AgentId = _ba.Id,
                Text = "Hỏi về lưu vết thao tác.",
                Rationale = "Người dùng tự nêu nhu cầu kiểm toán mà BA chưa hỏi.",
                Evidence = "cuối năm kiểm toán hay hỏi"
            });
            await seed.SaveChangesAsync();
        }

        await using var db = NewDb();
        var prompt = await new ChecklistNoteStore(db, TestOrgChart.NewProvider(db)).BuildForChatAsync(_ba, null);

        Assert.Equal("- Hỏi về lưu vết thao tác.", prompt);
    }

    [Fact]
    public async Task BuildForChat_NoActiveItem_ReturnsNull()
    {
        await SeedItemsAsync((null, "Chỉ có mục đã tắt.", ChecklistItemStatus.DisabledByUser));

        await using var db = NewDb();
        Assert.Null(await new ChecklistNoteStore(db, TestOrgChart.NewProvider(db)).BuildForChatAsync(_ba, DeptCode));
    }

    [Fact]
    public async Task BuildForChat_OverCharBudget_StopsAtItemBoundary()
    {
        var longText = new string('x', 390);
        await SeedItemsAsync(Enumerable.Range(0, 25).Select(i => ((string?)null, $"{i:D2} {longText}", ChecklistItemStatus.Active)).ToArray());

        await using var db = NewDb();
        var prompt = await new ChecklistNoteStore(db, TestOrgChart.NewProvider(db)).BuildForChatAsync(_ba, null);

        Assert.True(prompt!.Length <= 4000, $"prompt dài {prompt.Length} ký tự");
        // Mọi dòng lọt vào phải NGUYÊN VẸN — blob cũ cắt cứng ở ký tự thứ 4000, cụt giữa câu.
        Assert.All(prompt.Split('\n'), line => Assert.Equal(2 + 3 + longText.Length, line.Length));
    }

    [Fact]
    public async Task BuildForChat_HighestScoreFirst()
    {
        await SeedItemsAsync((null, "Mục gặp một lần.", ChecklistItemStatus.Active));
        await using (var seed = NewDb())
        {
            seed.AgentChecklistItems.Add(new AgentChecklistItem
            {
                AgentId = _ba.Id, Text = "Mục gặp ở năm dự án.", ProjectCount = 5,
                CreatedAt = DateTime.UtcNow, LastSeenAt = DateTime.UtcNow
            });
            await seed.SaveChangesAsync();
        }

        await using var db = NewDb();
        var prompt = await new ChecklistNoteStore(db, TestOrgChart.NewProvider(db)).BuildForChatAsync(_ba, null);

        Assert.StartsWith("- Mục gặp ở năm dự án.", prompt);
    }

    [Fact]
    public async Task MergeHarvest_NewLesson_WaitsForSecondProject_WithReasonSourceAndSighting()
    {
        var projectId = await SeedProjectAsync();

        var outcome = await MergeAsync(DeptCode, new ChecklistLesson
        {
            Text = "- Hỏi ai duyệt khi quản lý vắng.", Rationale = "BA chưa hỏi người duyệt thay.", Evidence = "sếp em nghỉ thì ai duyệt?"
        }, projectId);

        Assert.Equal(1, outcome.Added);
        await using var db = NewDb();
        var item = await db.AgentChecklistItems.Include(x => x.Sightings).SingleAsync();
        Assert.Equal("Hỏi ai duyệt khi quản lý vắng.", item.Text); // gạch đầu dòng của model bị bóc.
        Assert.Equal(DeptCode, item.DepartmentCode);
        Assert.Equal(projectId, item.SourceProjectId);
        // Một dự án chưa đủ để vào prompt — có thể chỉ là chuyện riêng của dự án đó.
        Assert.Equal(ChecklistItemStatus.Pending, item.Status);
        Assert.Equal(1, item.ProjectCount);
        Assert.Equal(projectId, Assert.Single(item.Sightings).ProjectId);
        Assert.Null(await new ChecklistNoteStore(db, TestOrgChart.NewProvider(db)).BuildForChatAsync(_ba, DeptCode));
    }

    // Lõi của việc chống trùng: model trỏ mã của mục đã có ⇒ KHÔNG thêm câu mới, chỉ ghi thêm một lần
    // gặp — và lần gặp từ dự án thứ hai chính là thứ bật mục đang chờ.
    [Fact]
    public async Task MergeHarvest_ReinforcesByReference_SecondProjectActivatesPendingItem()
    {
        var first = await SeedProjectAsync();
        var second = await SeedProjectAsync();
        await MergeAsync(null, new ChecklistLesson { Text = "Hỏi ai duyệt thay khi người duyệt vắng." }, first);

        var context = await LoadContextAsync(null);
        var code = context.Refs.Single().Key;
        Assert.Contains($"[{code}] Hỏi ai duyệt thay khi người duyệt vắng.", context.Text);

        var outcome = await MergeAsync(null, new ChecklistLesson
        {
            Text = "Xác định người phê duyệt dự phòng khi quản lý nghỉ phép.", Reinforces = $"[{code}]", Evidence = "chị trưởng phòng nghỉ thì ai ký?"
        }, second, context);

        Assert.Equal(0, outcome.Added);
        Assert.Equal(1, outcome.Reinforced);
        await using var db = NewDb();
        var item = await db.AgentChecklistItems.Include(x => x.Sightings).SingleAsync();
        Assert.Equal("Hỏi ai duyệt thay khi người duyệt vắng.", item.Text); // lời văn cũ giữ nguyên.
        Assert.Equal(2, item.ProjectCount);
        Assert.Equal(ChecklistItemStatus.Active, item.Status);
        Assert.Equal(2, item.Sightings.Count);
        Assert.Contains(item.Sightings, x => x.ProjectId == second && x.Evidence == "chị trưởng phòng nghỉ thì ai ký?");
    }

    // Cùng một dự án gặp lại cùng khoảng trống (ghi chú Brief rồi ghi chú POC) vẫn chỉ là MỘT dự án.
    [Fact]
    public async Task MergeHarvest_SameProjectAgain_DoesNotCountTwice()
    {
        var projectId = await SeedProjectAsync();
        await MergeAsync(null, new ChecklistLesson { Text = "Hỏi về lưu vết thao tác." }, projectId);

        await MergeAsync(null, new ChecklistLesson { Text = "hỏi về lưu vết thao tác" }, projectId, sourceKind: ChecklistItemSource.PocFeedback);

        var item = await NewDb().AgentChecklistItems.Include(x => x.Sightings).SingleAsync();
        Assert.Equal(1, item.ProjectCount);
        Assert.Equal(ChecklistItemStatus.Pending, item.Status);
        Assert.Single(item.Sightings);
    }

    // Trùng chữ (khác hoa/thường, dấu câu) với mục có sẵn mà model QUÊN trỏ mã ⇒ vẫn là gặp lại, không thêm.
    [Fact]
    public async Task MergeHarvest_SameWordingWithoutReference_StillReinforces()
    {
        await SeedItemsAsync((null, "Hỏi về lưu vết thao tác.", ChecklistItemStatus.Active));

        var outcome = await MergeAsync(null, new ChecklistLesson { Text = "HỎI về lưu vết thao tác!" }, await SeedProjectAsync());

        Assert.Equal(0, outcome.Added);
        Assert.Equal(2, (await NewDb().AgentChecklistItems.SingleAsync()).ProjectCount);
    }

    [Theory]
    [InlineData("Hỏi ai duyệt khi quản lý vắng.")]
    [InlineData("hỏi ai duyệt khi quản lý vắng")] // khác hoa/thường + dấu câu
    [InlineData("- Hỏi  ai  duyệt   khi quản lý vắng!")] // khác khoảng trắng + gạch đầu dòng
    public async Task MergeHarvest_DoesNotRelearnDisabledLesson(string reworded)
    {
        await SeedItemsAsync((null, "Hỏi ai duyệt khi quản lý vắng.", ChecklistItemStatus.DisabledByUser));

        var outcome = await MergeAsync(null, new ChecklistLesson { Text = reworded }, null);

        Assert.Equal(0, outcome.Added);
        Assert.Equal(0, outcome.Reinforced);
        Assert.Equal(ChecklistItemStatus.DisabledByUser, (await NewDb().AgentChecklistItems.SingleAsync()).Status);
    }

    [Fact]
    public async Task MergeHarvest_TakesAtMostFiveNewLessonsPerRound_ButReinforcementsDoNotCount()
    {
        await SeedItemsAsync((null, "Mục cũ.", ChecklistItemStatus.Active));
        var lessons = Enumerable.Range(0, 9).Select(i => new ChecklistLesson { Text = $"Bài học số {i}." })
            .Append(new ChecklistLesson { Text = "Mục cũ." })
            .ToArray();

        var outcome = await MergeAsync(null, lessons, await SeedProjectAsync());

        Assert.Equal(ChecklistNoteStore.MaxLessonsPerHarvest, outcome.Added);
        Assert.Equal(1, outcome.Reinforced);
    }

    // Vượt trần ⇒ đẩy ra mục ĐIỂM THẤP nhất, không phải mục cũ nhất: bài học gốc đã được nhiều dự án chứng
    // thực không được nhường chỗ cho một mục vừa gặp lần đầu. Không mục nào bị xóa.
    [Fact]
    public async Task MergeHarvest_OverBucketCap_SetsAsideLowestScore_NotOldest()
    {
        var cap = ChecklistNoteStore.MaxActiveItemsPerBucket;
        var now = DateTime.UtcNow;
        await using (var seed = NewDb())
        {
            for (var i = 0; i < cap; i++)
            {
                seed.AgentChecklistItems.Add(new AgentChecklistItem
                {
                    AgentId = _ba.Id, Text = $"Mục cũ {i:D2}.",
                    // Mục cũ nhất (00) lại là mục được nhiều dự án gặp nhất.
                    ProjectCount = i == 0 ? 6 : 2,
                    CreatedAt = now.AddDays(-30 + i), UpdatedAt = now.AddDays(-30 + i), LastSeenAt = now.AddDays(-30 + i)
                });
            }
            seed.AgentChecklistItems.Add(new AgentChecklistItem
            {
                AgentId = _ba.Id, Text = "Mục chờ.", Status = ChecklistItemStatus.Pending, CreatedAt = now, LastSeenAt = now
            });
            await seed.SaveChangesAsync();
        }

        await MergeAsync(null, new ChecklistLesson { Text = "Mục chờ." }, await SeedProjectAsync());

        var items = await NewDb().AgentChecklistItems.ToListAsync();
        Assert.Equal(cap + 1, items.Count); // không mục nào bị xóa.
        Assert.Equal(cap, items.Count(x => x.Status == ChecklistItemStatus.Active));
        Assert.Equal(ChecklistItemStatus.Active, items.Single(x => x.Text == "Mục cũ 00.").Status);
        Assert.Equal(ChecklistItemStatus.Active, items.Single(x => x.Text == "Mục chờ.").Status);
        // Mục 2 dự án gặp lâu nhất chưa ai gặp lại = điểm thấp nhất.
        Assert.Equal(ChecklistItemStatus.DisabledByOverflow, items.Single(x => x.Text == "Mục cũ 01.").Status);
    }

    // Mục bị đẩy ra vì đầy CHƯA bị ai bác bỏ: nó có mã để được gặp lại, và gặp lại thì quay về.
    [Fact]
    public async Task MergeHarvest_SetAsideItemHitAgain_ComesBack()
    {
        await SeedItemsAsync((null, "Mục đang nghỉ.", ChecklistItemStatus.DisabledByOverflow));
        var context = await LoadContextAsync(null);

        await MergeAsync(null, new ChecklistLesson { Text = "Một câu khác hẳn.", Reinforces = context.Refs.Single().Key }, await SeedProjectAsync(), context);

        var item = await NewDb().AgentChecklistItems.SingleAsync();
        Assert.Equal(ChecklistItemStatus.Active, item.Status);
        Assert.Equal(2, item.ProjectCount);
    }

    [Fact]
    public async Task MergeHarvest_ReferenceToMergedItem_ReinforcesTheItemItWasMergedInto()
    {
        await SeedItemsAsync(
            (null, "Mục giữ lại.", ChecklistItemStatus.Active),
            (null, "Mục đã gộp.", ChecklistItemStatus.Merged));
        await using (var db = NewDb())
        {
            var keep = await db.AgentChecklistItems.SingleAsync(x => x.Text == "Mục giữ lại.");
            (await db.AgentChecklistItems.SingleAsync(x => x.Text == "Mục đã gộp.")).MergedIntoId = keep.Id;
            await db.SaveChangesAsync();
        }

        await MergeAsync(null, new ChecklistLesson { Text = "mục đã gộp" }, await SeedProjectAsync());

        var items = await NewDb().AgentChecklistItems.ToListAsync();
        Assert.Equal(2, items.Single(x => x.Text == "Mục giữ lại.").ProjectCount);
        Assert.Equal(ChecklistItemStatus.Merged, items.Single(x => x.Text == "Mục đã gộp.").Status);
    }

    [Fact]
    public async Task MergeHarvest_PendingItemNobodyHitsForTooLong_IsRemoved()
    {
        var old = DateTime.UtcNow.AddDays(-ChecklistNoteStore.PendingExpiryDays - 1);
        await using (var seed = NewDb())
        {
            seed.AgentChecklistItems.Add(new AgentChecklistItem
            {
                AgentId = _ba.Id, Text = "Mục chờ quá hạn.", Status = ChecklistItemStatus.Pending, CreatedAt = old, LastSeenAt = old
            });
            await seed.SaveChangesAsync();
        }

        var outcome = await MergeAsync(null, Array.Empty<ChecklistLesson>(), await SeedProjectAsync());

        Assert.Equal(1, outcome.Expired);
        Assert.Empty(await NewDb().AgentChecklistItems.ToListAsync());
    }

    // Lượt chat nạp CẢ bucket chung lẫn bucket phòng ban, nên vòng harvest của bucket phòng ban phải thấy
    // bucket chung — không thì cùng một ý nằm ở cả hai và agent đọc nó hai lần.
    [Fact]
    public async Task DepartmentHarvest_SeesCommonBucket_AndReinforcesItInsteadOfDuplicating()
    {
        await SeedItemsAsync((null, "Hỏi về lưu vết thao tác.", ChecklistItemStatus.Active));
        var context = await LoadContextAsync(DeptCode);
        Assert.Contains("Checklist chung", context.Text);
        Assert.Contains("Hỏi về lưu vết thao tác.", context.Text);

        var outcome = await MergeAsync(DeptCode, new ChecklistLesson { Text = "Hỏi về lưu vết thao tác." }, await SeedProjectAsync(), context);

        Assert.Equal(0, outcome.Added);
        var item = await NewDb().AgentChecklistItems.SingleAsync();
        Assert.Null(item.DepartmentCode);
        Assert.Equal(2, item.ProjectCount);
    }

    // Danh sách cấm chỉ gồm mục NGƯỜI DÙNG tắt. Mục do hệ thống cất đi (đầy) có mã để gặp lại, không bị
    // đối xử như đã bị bác bỏ — trước đây cả hai chung một tiêu đề "người dùng đã tắt".
    [Fact]
    public async Task HarvestContext_BlocklistHoldsOnlyUserDisabledItems()
    {
        await SeedItemsAsync(
            (null, "Mục đang dùng.", ChecklistItemStatus.Active),
            (null, "Mục người dùng đã tắt.", ChecklistItemStatus.DisabledByUser),
            (null, "Mục bị đẩy ra vì đầy.", ChecklistItemStatus.DisabledByOverflow),
            (null, "Mục đang chờ.", ChecklistItemStatus.Pending));

        var context = (await LoadContextAsync(null)).Text;

        var blockedAt = context.IndexOf("đã bị loại", StringComparison.Ordinal);
        Assert.True(context.IndexOf("Mục đang dùng.", StringComparison.Ordinal) < blockedAt);
        Assert.True(context.IndexOf("Mục bị đẩy ra vì đầy.", StringComparison.Ordinal) < blockedAt);
        Assert.True(context.IndexOf("Mục đang chờ.", StringComparison.Ordinal) < blockedAt);
        Assert.True(context.IndexOf("Mục người dùng đã tắt.", StringComparison.Ordinal) > blockedAt);
        Assert.DoesNotContain("] Mục người dùng đã tắt.", context); // không có mã ⇒ không trỏ "reinforces" được.
    }

    // Worker chạy nhiều task song song: hai vòng harvest cùng bucket, cùng một câu, mỗi bên nạp ngữ cảnh
    // TRƯỚC khi bên kia ghi. Khóa ghi + đọc lại dữ liệu mới bảo đảm câu đó vào kho đúng một lần.
    [Fact]
    public async Task ConcurrentHarvests_SameLesson_StoredOnce()
    {
        var dbName = $"file:checklist-{Guid.NewGuid():N}?mode=memory&cache=shared";
        await using var keepAlive = new SqliteConnection($"DataSource={dbName}");
        keepAlive.Open();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"DataSource={dbName}").Options;
        Guid p1, p2;
        await using (var setup = new AppDbContext(options, new PassthroughApiKeyProtector()))
        {
            setup.Database.EnsureCreated();
            var model = new AiModel { Id = Guid.NewGuid(), ModelId = "test" };
            setup.AiModels.Add(model);
            setup.Agents.Add(new Agent { Id = _ba.Id, RoleKey = AgentRoleKey.BusinessAnalyst, AiModelId = model.Id });
            p1 = Guid.NewGuid();
            p2 = Guid.NewGuid();
            setup.Projects.AddRange(new Project { Id = p1, Name = "P1" }, new Project { Id = p2, Name = "P2" });
            await setup.SaveChangesAsync();
        }

        async Task<ChecklistMergeOutcome> Harvest(Guid projectId, ChecklistHarvestContext context)
        {
            await using var db = new AppDbContext(options, new PassthroughApiKeyProtector());
            return await new ChecklistNoteStore(db, TestOrgChart.NewProvider(db))
                .MergeHarvestAsync(_ba, null, context, new[] { new ChecklistLesson { Text = "Hỏi về lưu vết thao tác." } }, ChecklistItemSource.Conversation, projectId);
        }

        // Cả hai cùng nạp ngữ cảnh lúc kho còn rỗng — đúng tình huống hai task chạy song song.
        var results = await Task.WhenAll(Harvest(p1, ChecklistHarvestContext.Empty), Harvest(p2, ChecklistHarvestContext.Empty));

        Assert.Equal(1, results.Sum(r => r.Added));
        await using var check = new AppDbContext(options, new PassthroughApiKeyProtector());
        var item = await check.AgentChecklistItems.SingleAsync();
        Assert.Equal(2, item.ProjectCount);
        Assert.Equal(ChecklistItemStatus.Active, item.Status);
    }

    private async Task<ChecklistHarvestContext> LoadContextAsync(string? departmentCode)
    {
        await using var db = NewDb();
        return await new ChecklistNoteStore(db, TestOrgChart.NewProvider(db)).LoadHarvestContextAsync(_ba, departmentCode);
    }

    private Task<ChecklistMergeOutcome> MergeAsync(string? departmentCode, ChecklistLesson lesson, Guid? projectId, ChecklistHarvestContext? context = null, ChecklistItemSource sourceKind = ChecklistItemSource.Conversation) =>
        MergeAsync(departmentCode, new[] { lesson }, projectId, context, sourceKind);

    private async Task<ChecklistMergeOutcome> MergeAsync(string? departmentCode, ChecklistLesson[] lessons, Guid? projectId, ChecklistHarvestContext? context = null, ChecklistItemSource sourceKind = ChecklistItemSource.Conversation)
    {
        await using var db = NewDb();
        return await new ChecklistNoteStore(db, TestOrgChart.NewProvider(db))
            .MergeHarvestAsync(_ba, departmentCode, context ?? ChecklistHarvestContext.Empty, lessons, sourceKind, projectId);
    }

    private async Task<Guid> SeedProjectAsync()
    {
        await using var db = NewDb();
        var project = new Project { Id = Guid.NewGuid(), Name = "P" };
        db.Projects.Add(project);
        await db.SaveChangesAsync();
        return project.Id;
    }

    private async Task SeedItemsAsync(params (string? DepartmentCode, string Text, ChecklistItemStatus Status)[] items)
    {
        await using var db = NewDb();
        var createdAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (var i = 0; i < items.Length; i++)
        {
            db.AgentChecklistItems.Add(new AgentChecklistItem
            {
                AgentId = _ba.Id,
                DepartmentCode = items[i].DepartmentCode,
                Text = items[i].Text,
                Status = items[i].Status,
                CreatedAt = createdAt.AddSeconds(i),
                UpdatedAt = createdAt.AddSeconds(i),
                LastSeenAt = createdAt.AddSeconds(i)
            });
        }
        await db.SaveChangesAsync();
    }

    private AppDbContext NewDb() => new(_options, new PassthroughApiKeyProtector());

    public void Dispose() => _connection.Dispose();
}
