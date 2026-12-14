using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Services.Llm;
using ICOGenerator.Services.Llm.CallLogs;
using ICOGenerator.Services.Prompts;
using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Requirements.Chat;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Xunit;

namespace ICOGenerator.Tests.Requirements;

// Bộ nhớ hội thoại: giữ cửa sổ lượt gần nhất nguyên văn (short-term) và GỘP DẦN các lượt cũ thành một
// tóm tắt bền (long-term). Các test chốt: (1) dưới ngưỡng thì KHÔNG tóm tắt — gửi nguyên văn tất cả;
// (2) đủ ngưỡng thì gộp lô lượt cũ, dời con trỏ, cửa sổ co lại; (3) tóm tắt lỗi thì fail-open (giữ
// nguyên, không mất lượt nào); (4) NGƯỠNG ĐO BẰNG TOKEN chứ không đếm lượt — vài lượt rất dài cũng đủ
// kích hoạt, còn nhiều lượt ngắn thì không.
//
// Model của các test: ContextWindow mặc định 128.000 ⇒ PromptBudget.ConversationTokens = 32.000, nhưng
// RecentWindowTokensFor kẹp lại ở DefaultRecentWindowTokens = 20.000. Mỗi lượt seed dài 1.000 ký tự
// ⇒ ~290 token sau khi render, nên 40 lượt (~11.600 token) vẫn nằm dưới trần token và TRẦN LƯỢT (40) là
// cái chặn — trừ các test cố ý dựng lượt dài.
public class ConversationMemoryServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly Agent _ba;
    private readonly AiModel _model = new() { Id = Guid.NewGuid(), ModelId = "test" };

    public ConversationMemoryServiceTests()
    {
        _ba = new Agent { Id = Guid.NewGuid(), AiModelId = _model.Id };

        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;

        using var db = NewDb();
        db.Database.EnsureCreated();
        // BA agent + model: AgentConversation có FK (Restrict) tới Agent, nên phải tồn tại trước khi seed lượt.
        db.AiModels.Add(_model);
        db.Agents.Add(_ba);
        db.SaveChanges();
    }

    [Fact]
    public async Task LoadAsync_BelowThreshold_DoesNotSummarize_AndSendsAllVerbatim()
    {
        // 45 lượt: thừa 5 lượt ngoài cửa sổ 40, nhưng chỉ ~1.260 token (< ngưỡng 5.000) ⇒ chưa gộp.
        var projectId = await SeedConversationAsync(turns: 45);
        var llm = new FakeLlm();

        await using var db = NewDb();
        var project = await db.Projects.FirstAsync(p => p.Id == projectId);
        var sut = new ConversationMemoryService(db, llm, new StubPrompts());
        var memory = await sut.LoadAsync(project, _ba, _model);

        Assert.Null(memory.Summary);
        Assert.Equal(45, memory.RecentTurns.Count);
        Assert.Equal(0, llm.Calls);
        Assert.Equal(0, project.SummarizedTurnCount);
    }

    [Fact]
    public async Task LoadAsync_AtThreshold_FoldsOldestBatch_AndShrinksWindow()
    {
        // 60 lượt: thừa 20 lượt ngoài cửa sổ 40 ⇒ ~5.040 token, vừa đạt ngưỡng 5.000 ⇒ gộp 20 lượt cũ nhất.
        var projectId = await SeedConversationAsync(turns: 60);
        var llm = new FakeLlm { Reply = "tóm tắt 20 lượt đầu" };

        await using var db = NewDb();
        var project = await db.Projects.FirstAsync(p => p.Id == projectId);
        var sut = new ConversationMemoryService(db, llm, new StubPrompts());
        var memory = await sut.LoadAsync(project, _ba, _model);

        Assert.Equal(1, llm.Calls);
        Assert.Equal("tóm tắt 20 lượt đầu", memory.Summary);
        Assert.Equal(ConversationMemoryService.RecentWindowTurns, memory.RecentTurns.Count);
        // Cửa sổ verbatim là PHẦN ĐUÔI: lượt đầu tiên còn lại là lượt thứ 21 (index 20, 0-based).
        Assert.StartsWith("turn-20:", memory.RecentTurns[0].Message);

        // Con trỏ đã được lưu bền.
        var reloaded = await NewDb().Projects.FirstAsync(p => p.Id == projectId);
        Assert.Equal(20, reloaded.SummarizedTurnCount);
        Assert.Equal("tóm tắt 20 lượt đầu", reloaded.ConversationSummary);
    }

    [Fact]
    public async Task LoadAsync_WhenSummaryCallFails_FailsOpen_KeepsAllTurnsAndNoPointerMove()
    {
        var projectId = await SeedConversationAsync(turns: 60);
        var llm = new FakeLlm { Fail = true };

        await using var db = NewDb();
        var project = await db.Projects.FirstAsync(p => p.Id == projectId);
        var sut = new ConversationMemoryService(db, llm, new StubPrompts());
        var memory = await sut.LoadAsync(project, _ba, _model);

        Assert.Equal(1, llm.Calls);
        Assert.Null(memory.Summary);
        Assert.Equal(0, project.SummarizedTurnCount);
        // Không gộp được ⇒ KHÔNG mất lượt nào: cả 60 vẫn gửi nguyên văn.
        Assert.Equal(60, memory.RecentTurns.Count);
    }

    [Fact]
    public async Task LoadAsync_FoldsIncrementally_AcrossTwoBatches()
    {
        var projectId = await SeedConversationAsync(turns: 60);
        var llm = new FakeLlm { Reply = "S1" };

        // Lô 1: 60 lượt ⇒ gộp 20, con trỏ = 20.
        await using (var db = NewDb())
        {
            var project = await db.Projects.FirstAsync(p => p.Id == projectId);
            await new ConversationMemoryService(db, llm, new StubPrompts()).LoadAsync(project, _ba, _model);
        }

        // Thêm 20 lượt nữa (tổng 80): chưa gộp 60, thừa 20 ngoài cửa sổ ⇒ đủ ngưỡng, gộp tiếp, con trỏ = 40.
        await AppendTurnsAsync(projectId, from: 60, count: 20);
        llm.Reply = "S2";
        await using (var db = NewDb())
        {
            var project = await db.Projects.FirstAsync(p => p.Id == projectId);
            var memory = await new ConversationMemoryService(db, llm, new StubPrompts()).LoadAsync(project, _ba, _model);
            Assert.Equal("S2", memory.Summary);
            Assert.Equal(40, memory.RecentTurns.Count);
            Assert.StartsWith("turn-40:", memory.RecentTurns[0].Message);
        }

        Assert.Equal(2, llm.Calls);
        var reloaded = await NewDb().Projects.FirstAsync(p => p.Id == projectId);
        Assert.Equal(40, reloaded.SummarizedTurnCount);
    }

    // ĐÂY LÀ LÝ DO ĐỔI TỪ ĐẾM LƯỢT SANG ĐẾM TOKEN. Mười lượt rất dài (một lượt dán bảng phân quyền dài
    // bằng vài chục lượt gật đầu bằng chip) đã vượt xa trần token của cửa sổ, trong khi luật đếm lượt cũ
    // (cửa sổ 20 + lô 10) sẽ không gộp gì cho tới lượt thứ 30 — tức prompt cứ phình mà không ai chặn.
    [Fact]
    public async Task LoadAsync_FewButVeryLongTurns_StillFold_BecauseWindowIsMeasuredInTokens()
    {
        var projectId = await SeedConversationAsync(turns: 0);
        await AppendTurnsAsync(projectId, from: 0, count: 10, messageChars: 12_000);
        var llm = new FakeLlm { Reply = "S" };

        await using var db = NewDb();
        var project = await db.Projects.FirstAsync(p => p.Id == projectId);
        var memory = await new ConversationMemoryService(db, llm, new StubPrompts()).LoadAsync(project, _ba, _model);

        Assert.Equal(1, llm.Calls);
        Assert.Equal("S", memory.Summary);
        // Cửa sổ co lại còn 5 lượt (~17.600 token) — lượt thứ 6 sẽ vượt trần 20.000.
        Assert.Equal(5, memory.RecentTurns.Count);
        Assert.Equal(5, project.SummarizedTurnCount);
    }

    // Một lượt đơn lẻ dài hơn cả trần token KHÔNG được phép làm cửa sổ rỗng: gộp sạch tới lượt cuối là bỏ
    // đi chính câu người dùng vừa nói.
    [Fact]
    public void ComputeFoldableCount_AlwaysKeepsAtLeastOneTurn()
    {
        var giant = new List<AgentConversation>
        {
            new() { Role = "user", Message = Filler(400_000) }
        };

        Assert.Equal(0, ConversationMemoryService.ComputeFoldableCount(giant, windowTokens: 20_000));
    }

    // MỐC DUYỆT BRIEF (chế độ yêu cầu thay đổi): phần trước mốc phải được gộp vào tóm tắt NGAY, dù còn xa
    // mới đủ lô — bản Brief đã duyệt chở nó, nên gửi lại nguyên văn chỉ là trả tiền lần hai. Đây là buổi
    // phỏng vấn ngắn (34 lượt) của log BAChat 2026-11-20: luật lô thường không bao giờ gộp, nên trước đây
    // cả buổi phỏng vấn đi nguyên văn ở mọi lượt sau khi duyệt.
    [Fact]
    public async Task LoadAsync_FoldThroughApprovalMark_FoldsEverythingBeforeTheMark_EvenBelowTheBatch()
    {
        var projectId = await SeedConversationAsync(turns: 12);
        var llm = new FakeLlm();

        await using var db = NewDb();
        var project = await db.Projects.FirstAsync(p => p.Id == projectId);
        var memory = await new ConversationMemoryService(db, llm, new StubPrompts())
            .LoadAsync(project, _ba, _model, foldThroughTurn: 10);

        Assert.Equal(1, llm.Calls);
        Assert.Equal("summary", memory.Summary);
        Assert.Equal(10, project.SummarizedTurnCount);
        Assert.Equal(new[] { "turn-10:", "turn-11:" }, memory.RecentTurns.Select(t => t.Message[..8]).ToArray());
    }

    // Đã gộp qua mốc rồi ⇒ không gọi lại; tóm tắt lỗi ⇒ fail-open như mọi lần gộp khác (không mất lượt nào).
    [Fact]
    public async Task LoadAsync_FoldThroughApprovalMark_IsIdempotent_AndFailsOpen()
    {
        var projectId = await SeedConversationAsync(turns: 12);

        await using (var db = NewDb())
        {
            var failing = new FakeLlm { Fail = true };
            var project = await db.Projects.FirstAsync(p => p.Id == projectId);
            var memory = await new ConversationMemoryService(db, failing, new StubPrompts())
                .LoadAsync(project, _ba, _model, foldThroughTurn: 10);

            Assert.Equal(12, memory.RecentTurns.Count);
            Assert.Equal(0, project.SummarizedTurnCount);
        }

        await using (var db = NewDb())
        {
            var llm = new FakeLlm();
            var project = await db.Projects.FirstAsync(p => p.Id == projectId);
            var sut = new ConversationMemoryService(db, llm, new StubPrompts());
            await sut.LoadAsync(project, _ba, _model, foldThroughTurn: 10);
            await sut.LoadAsync(project, _ba, _model, foldThroughTurn: 10);

            Assert.Equal(1, llm.Calls);
        }
    }

    [Theory]
    [InlineData(12, 0, 10, 10)]  // gộp đúng tới mốc
    [InlineData(2, 10, 10, 0)]   // đã gộp tới mốc
    [InlineData(5, 0, 5, 4)]     // mốc trùng lượt cuối ⇒ chừa lại một lượt nguyên văn
    [InlineData(12, 0, 0, 0)]    // không ép
    public void ForcedFoldCount_StopsAtTheMark_AndKeepsOneTurn(int unsummarized, int summarized, int mark, int expected)
        => Assert.Equal(expected, ConversationMemoryService.ForcedFoldCount(unsummarized, summarized, mark));

    private async Task<Guid> SeedConversationAsync(int turns)
    {
        var projectId = Guid.NewGuid();
        await using var db = NewDb();
        db.Projects.Add(new Project { Id = projectId, Name = "P" });
        await db.SaveChangesAsync();
        await AppendTurnsAsync(projectId, from: 0, count: turns);
        return projectId;
    }

    // messageChars: độ dài mỗi lượt. Mặc định 1.000 ký tự ⇒ ~290 token sau render, đủ để một lô 20 lượt
    // vượt ngưỡng 5.000 token mà 40 lượt vẫn lọt trần token của cửa sổ.
    private async Task AppendTurnsAsync(Guid projectId, int from, int count, int messageChars = 1_000)
    {
        await using var db = NewDb();
        var baseTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (var i = from; i < from + count; i++)
        {
            var prefix = $"turn-{i}:";
            db.AgentConversations.Add(new AgentConversation
            {
                ProjectId = projectId,
                AgentId = _ba.Id,
                Role = i % 2 == 0 ? "user" : "assistant",
                Message = prefix + Filler(Math.Max(0, messageChars - prefix.Length)),
                CreatedAt = baseTime.AddSeconds(i)
            });
        }
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Nội dung lượt: câu tiếng Việt có dấu lặp lại (~3,4 ký tự/token). KHÔNG dùng
    /// <c>new string('x', n)</c>: BPE gộp 'xxxxxxxx' thành MỘT token nên chuỗi lặp một ký tự ra 8 ký
    /// tự/token — rẻ hơn 2,4 lần lượt chat thật, và ngưỡng gộp đo bằng TOKEN sẽ không bao giờ chạm tới ở
    /// mật độ đó.
    /// </summary>
    private const string FillerUnit = "Nhân viên đăng ký khóa học tự chọn, trưởng bộ phận duyệt yêu cầu. ";

    private static string Filler(int chars) =>
        chars <= 0 ? string.Empty : string.Concat(Enumerable.Repeat(FillerUnit, chars / FillerUnit.Length + 1))[..chars];

    private AppDbContext NewDb() => new(_options, new PassthroughApiKeyProtector());

    public void Dispose() => _connection.Dispose();

    // Fake ILlmClient: chỉ phục vụ đường tóm tắt (ChatWithLogAsync). Đếm số lần gọi và trả/đẩy lỗi theo cấu hình.
    private sealed class FakeLlm : ILlmClient
    {
        public int Calls;
        public string Reply = "summary";
        public bool Fail;

        public Task<LlmCallResult> ChatWithLogAsync(AiModel model, List<ChatMessage> messages, ModelCallLogContext logContext, Action<string>? onToken = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new LlmCallResult
            {
                IsSuccess = !Fail,
                Content = Fail ? string.Empty : Reply,
                ErrorMessage = Fail ? "boom" : null
            });
        }

        public Task<(LlmCallResult Result, T? Value)> ChatStructuredAsync<T>(AiModel model, List<ChatMessage> messages, ModelCallLogContext logContext, Action<string>? onToken = null, CancellationToken cancellationToken = default) where T : class
            => throw new NotSupportedException();
    }

    private sealed class StubPrompts : PromptTemplateService
    {
        public StubPrompts() : base(null!) { }
        public override string Get(string relativePath) => "## tóm tắt";
    }
}
