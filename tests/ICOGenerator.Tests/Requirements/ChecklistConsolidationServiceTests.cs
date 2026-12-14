using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Llm;
using ICOGenerator.Services.Prompts;
using ICOGenerator.Services.Requirements;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using ICOGenerator.Tests;
using ICOGenerator.Services.Learning;
using ICOGenerator.Services.Llm.CallLogs;

namespace ICOGenerator.Tests.Requirements;

// Vòng gộp checklist: dọn các mục TRÙNG Ý tích dần qua nhiều dự án. Các test chốt: (1) chỉ chạy khi một
// bucket tích đủ mục chưa xét — không thì không tốn lời gọi nào; (2) gộp chuyển số dự án + lần gặp sang
// mục giữ lại, không đếm một dự án hai lần; (3) mục bị gộp còn đó (Merged), không bị xóa; (4) KHÔNG đụng
// mục người dùng đã tắt; (5) mục giữ lại đang chờ mà nhận một mục đang dùng thì được bật; (6) lời gọi lỗi
// ⇒ không đánh dấu gì, lần sau thử lại.
public class ChecklistConsolidationServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly Agent _ba = new() { Id = Guid.NewGuid(), RoleKey = AgentRoleKey.BusinessAnalyst };
    private readonly Guid _projectId = Guid.NewGuid();

    public ChecklistConsolidationServiceTests()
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
        db.Projects.Add(new Project { Id = _projectId, Name = "P" });
        db.SaveChanges();
    }

    [Fact]
    public async Task BelowThreshold_DoesNotCallLlm()
    {
        for (var i = 0; i < ChecklistConsolidationService.UnreviewedItemsToTrigger - 1; i++)
            await AddAsync($"Mục {i}.", ChecklistItemStatus.Active);
        var llm = new FakeLlm();

        await using var db = NewDb();
        await NewService(db, llm).TryConsolidateAsync(_projectId);

        Assert.Equal(0, llm.Calls);
    }

    [Fact]
    public async Task AtThreshold_MergesDuplicates_AndMarksEveryItemReviewed()
    {
        for (var i = 0; i < ChecklistConsolidationService.UnreviewedItemsToTrigger - 2; i++)
            await AddAsync($"Mục khác {i}.", ChecklistItemStatus.Active);
        var keep = await AddAsync("Hỏi ai duyệt thay khi người duyệt vắng.", ChecklistItemStatus.Active, projectCount: 3);
        var dup = await AddAsync("Xác định người phê duyệt dự phòng.", ChecklistItemStatus.Pending);
        var llm = new FakeLlm();
        // Mã do service phát theo thứ tự điểm: mục 3 dự án đứng đầu (C1), mục chờ đứng cuối.
        llm.ReplyFor = text =>
        {
            var keepCode = CodeOf(text, "Hỏi ai duyệt thay khi người duyệt vắng.");
            var dupCode = CodeOf(text, "Xác định người phê duyệt dự phòng.");
            return $$"""{"groups":[{"keep":"{{keepCode}}","merge":["{{dupCode}}"]}]}""";
        };

        await using (var db = NewDb())
            await NewService(db, llm).TryConsolidateAsync(_projectId);

        Assert.Equal(1, llm.Calls);
        var items = await NewDb().AgentChecklistItems.ToListAsync();
        var kept = items.Single(x => x.Id == keep);
        var merged = items.Single(x => x.Id == dup);
        Assert.Equal(4, kept.ProjectCount);
        Assert.Equal(ChecklistItemStatus.Merged, merged.Status);
        Assert.Equal(keep, merged.MergedIntoId);
        Assert.All(items, x => Assert.NotNull(x.ConsolidatedAt));

        // Đã xét hết ⇒ lần drain sau không gọi nữa.
        await using (var db = NewDb())
            await NewService(db, llm).TryConsolidateAsync(_projectId);
        Assert.Equal(1, llm.Calls);
    }

    [Fact]
    public async Task WhenLlmFails_NothingIsMarked_SoNextDrainRetries()
    {
        for (var i = 0; i < ChecklistConsolidationService.UnreviewedItemsToTrigger; i++)
            await AddAsync($"Mục {i}.", ChecklistItemStatus.Active);
        var llm = new FakeLlm { Fail = true };

        await using var db = NewDb();
        await NewService(db, llm).TryConsolidateAsync(_projectId);

        Assert.Equal(1, llm.Calls);
        Assert.All(await NewDb().AgentChecklistItems.ToListAsync(), x => Assert.Null(x.ConsolidatedAt));
    }

    // Cùng một dự án đã gặp cả hai mục ⇒ sau khi gộp vẫn chỉ là MỘT dự án, và lần gặp trùng bị bỏ.
    [Fact]
    public async Task Apply_MovesSightings_WithoutCountingAProjectTwice()
    {
        var shared = _projectId;
        var other = Guid.NewGuid();
        var keep = await AddAsync("Mục giữ.", ChecklistItemStatus.Active, projectCount: 2, sightings: new[] { shared, Guid.NewGuid() });
        var dup = await AddAsync("Mục trùng.", ChecklistItemStatus.Active, projectCount: 2, sightings: new[] { shared, other });

        await ApplyAsync(new[] { keep, dup }, ("C1", keep), ("C2", dup), new ChecklistMergeGroup { Keep = "C1", Merge = { "C2" } });

        await using var db = NewDb();
        var kept = await db.AgentChecklistItems.Include(x => x.Sightings).SingleAsync(x => x.Id == keep);
        Assert.Equal(3, kept.ProjectCount);
        Assert.Equal(3, kept.Sightings.Count);
        Assert.Contains(kept.Sightings, s => s.ProjectId == other);
        Assert.Empty(await db.AgentChecklistSightings.Where(s => s.ItemId == dup).ToListAsync());
    }

    [Fact]
    public async Task Apply_NeverTouchesUserDisabledItems()
    {
        var keep = await AddAsync("Mục giữ.", ChecklistItemStatus.Active);
        var blocked = await AddAsync("Mục người dùng đã tắt.", ChecklistItemStatus.DisabledByUser);

        await ApplyAsync(new[] { keep }, ("C1", keep), ("C2", blocked), new ChecklistMergeGroup { Keep = "C1", Merge = { "C2" } });

        Assert.Equal(ChecklistItemStatus.DisabledByUser, (await NewDb().AgentChecklistItems.SingleAsync(x => x.Id == blocked)).Status);
    }

    // Gộp không được làm một bài học đang có hiệu lực biến mất khỏi prompt.
    [Fact]
    public async Task Apply_PendingKeepAbsorbingActiveItem_BecomesActive()
    {
        var keep = await AddAsync("Mục chờ viết rõ hơn.", ChecklistItemStatus.Pending);
        var active = await AddAsync("Mục đang dùng.", ChecklistItemStatus.Active);

        await ApplyAsync(new[] { keep, active }, ("C1", keep), ("C2", active), new ChecklistMergeGroup { Keep = "C1", Merge = { "C2" } });

        await using var db = NewDb();
        Assert.Equal(ChecklistItemStatus.Active, (await db.AgentChecklistItems.SingleAsync(x => x.Id == keep)).Status);
        Assert.Equal(ChecklistItemStatus.Merged, (await db.AgentChecklistItems.SingleAsync(x => x.Id == active)).Status);
    }

    private async Task ApplyAsync(Guid[] reviewed, (string Code, Guid Id) a, (string Code, Guid Id) b, ChecklistMergeGroup group)
    {
        var refs = new ChecklistHarvestContext(string.Empty, new Dictionary<string, Guid> { [a.Code] = a.Id, [b.Code] = b.Id });
        await using var db = NewDb();
        await NewService(db, new FakeLlm()).ApplyAsync(_ba, null, reviewed, refs, new ChecklistConsolidationPlan { Groups = { group } });
    }

    private async Task<Guid> AddAsync(string text, ChecklistItemStatus status, int projectCount = 1, Guid[]? sightings = null)
    {
        await using var db = NewDb();
        var item = new AgentChecklistItem { AgentId = _ba.Id, Text = text, Status = status, ProjectCount = projectCount };
        db.AgentChecklistItems.Add(item);
        foreach (var projectId in sightings ?? Array.Empty<Guid>())
            db.AgentChecklistSightings.Add(new AgentChecklistSighting { ItemId = item.Id, ProjectId = projectId });
        await db.SaveChangesAsync();
        return item.Id;
    }

    private static string CodeOf(string prompt, string text)
    {
        var line = prompt.Split('\n').Single(l => l.Contains(text));
        var start = line.IndexOf('[') + 1;
        return line[start..line.IndexOf(']')];
    }

    private ChecklistConsolidationService NewService(AppDbContext db, FakeLlm llm) =>
        new(db, llm, new StubPrompts(), new ChecklistNoteStore(db, TestOrgChart.NewProvider(db)), NullLogger<ChecklistConsolidationService>.Instance);

    private AppDbContext NewDb() => new(_options, new PassthroughApiKeyProtector());

    public void Dispose() => _connection.Dispose();

    private sealed class FakeLlm : ILlmClient
    {
        public int Calls;
        public bool Fail;
        public Func<string, string> ReplyFor = _ => """{"groups":[]}""";

        public Task<LlmCallResult> ChatWithLogAsync(AiModel model, List<ChatMessage> messages, ModelCallLogContext logContext, Action<string>? onToken = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            var user = messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? string.Empty;
            return Task.FromResult(new LlmCallResult
            {
                IsSuccess = !Fail,
                Content = Fail ? string.Empty : ReplyFor(user),
                ErrorMessage = Fail ? "boom" : null
            });
        }

        public async Task<(LlmCallResult Result, T? Value)> ChatStructuredAsync<T>(AiModel model, List<ChatMessage> messages, ModelCallLogContext logContext, Action<string>? onToken = null, CancellationToken cancellationToken = default) where T : class
            => (await ChatWithLogAsync(model, messages, logContext, onToken, cancellationToken), null);
    }

    private sealed class StubPrompts : PromptTemplateService
    {
        public StubPrompts() : base(null!) { }
        public override string Get(string relativePath) => "## gộp checklist";
    }
}
