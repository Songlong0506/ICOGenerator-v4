using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Llm;
using ICOGenerator.Services.Llm.CallLogs;
using ICOGenerator.Services.Poc;
using ICOGenerator.Services.Prompts;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ICOGenerator.Tests.Artifacts;

// Tầng Visual QA: agent UI/UX (vision) chấm ảnh POC. Fail-open khi chưa cấu hình agent/model vision;
// có cấu hình thì trả issues/warnings có gắn tên màn hình cho Developer sửa.
public class PocVisualReviewerTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly Guid _projectId = Guid.NewGuid();

    public PocVisualReviewerTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;
        using var db = NewDb();
        db.Database.EnsureCreated();
        db.Projects.Add(new Project { Id = _projectId, Name = "P" });
        db.SaveChanges();
    }

    private static readonly IReadOnlyList<PocScreenshot> Shots = new[]
    {
        new PocScreenshot("Trang chủ", new byte[] { 1, 2, 3 })
    };

    [Fact]
    public async Task NoUiUxAgent_IsSkipped()
    {
        await using var db = NewDb();
        var sut = NewSut(db, new FakeLlm());

        Assert.False(await sut.IsConfiguredAsync());
        var report = await sut.ReviewAsync(_projectId, "spec", Shots);
        Assert.False(report.Ran);
    }

    [Fact]
    public async Task UiUxAgentWithoutVision_IsSkipped()
    {
        await SeedDesignerAsync(supportsVision: false);
        await using var db = NewDb();
        var sut = NewSut(db, new FakeLlm());

        Assert.False(await sut.IsConfiguredAsync());
        Assert.False((await sut.ReviewAsync(_projectId, "spec", Shots)).Ran);
    }

    [Fact]
    public async Task NoScreenshots_IsSkipped()
    {
        await SeedDesignerAsync(supportsVision: true);
        await using var db = NewDb();
        var sut = NewSut(db, new FakeLlm());

        var report = await sut.ReviewAsync(_projectId, "spec", Array.Empty<PocScreenshot>());
        Assert.False(report.Ran);
    }

    [Fact]
    public async Task VisionAgent_ReturnsIssuesTaggedWithScreen()
    {
        await SeedDesignerAsync(supportsVision: true);
        var llm = new FakeLlm
        {
            Result = new PocVisualReviewResult
            {
                Issues = { new PocVisualFinding { Screen = "Danh sách", Detail = "Bảng trống." } },
                Warnings = { new PocVisualFinding { Screen = "", Detail = "Canh lề lệch." } }
            }
        };

        await using var db = NewDb();
        var report = await NewSut(db, llm).ReviewAsync(_projectId, "spec", Shots);

        Assert.True(report.Ran);
        Assert.Equal("[Danh sách] Bảng trống.", Assert.Single(report.Issues));
        Assert.Equal("Canh lề lệch.", Assert.Single(report.Warnings));
    }

    // ---------------------------------------------------------------- điểm thiết kế (đợt 5)

    [Fact]
    public async Task VisionAgent_ScoreBelowTheBar_BecomesAWarning_AndIsReported()
    {
        await SeedDesignerAsync(supportsVision: true);
        var llm = new FakeLlm
        {
            Result = new PocVisualReviewResult
            {
                Scores =
                {
                    new PocVisualScore { Screen = "Danh sách", Hierarchy = 4, Alignment = 4, Density = 5, Consistency = 4, Note = "Gọn." },
                    new PocVisualScore { Screen = "Trang chủ", Hierarchy = 2, Alignment = 3, Density = 3, Consistency = 4, Note = "KPI và bảng cùng cỡ chữ." }
                }
            }
        };

        await using var db = NewDb();
        var report = await NewSut(db, llm).ReviewAsync(_projectId, "spec", Shots);

        Assert.Equal(2, report.Scores.Count);
        var warning = Assert.Single(report.Warnings);
        Assert.StartsWith("[Trang chủ] Design score 3.0/5 is below the production bar (3.5)", warning);
        Assert.Contains("KPI và bảng cùng cỡ chữ.", warning);
    }

    [Fact]
    public void DesignScore_OverallIsTheMeanOfTheFourCriteria_AndPassesAtTheBar()
    {
        var score = PocDesignScore.From(new PocVisualScore { Screen = " Inbox ", Hierarchy = 4, Alignment = 3, Density = 4, Consistency = 3 })!;

        Assert.Equal("Inbox", score.Screen);
        Assert.Equal(3.5, score.Overall);
        Assert.True(score.Passes);
        Assert.Null(score.Warning());
        Assert.Equal("[Inbox] 3.5/5 — hierarchy 4, alignment 3, density 4, consistency 3", score.Describe());
    }

    [Fact]
    public void DesignScore_ClampsOutOfRangeCriteria_AndDropsIncompleteRows()
    {
        var clamped = PocDesignScore.From(new PocVisualScore { Screen = "A", Hierarchy = 9, Alignment = 5, Density = 5, Consistency = 5 })!;
        Assert.Equal(5, clamped.Hierarchy);
        Assert.Equal(5.0, clamped.Overall);

        Assert.Null(PocDesignScore.From(new PocVisualScore { Screen = "", Hierarchy = 3, Alignment = 3, Density = 3, Consistency = 3 }));
        Assert.Null(PocDesignScore.From(new PocVisualScore { Screen = "A", Hierarchy = 3, Alignment = 0, Density = 3, Consistency = 3 }));
        Assert.Null(PocDesignScore.From(null));
    }

    [Fact]
    public void DesignScores_KeepTheLowestScorePerScreen()
    {
        var scores = PocVisualReviewer.Scores(new[]
        {
            new PocVisualScore { Screen = "Inbox", Hierarchy = 5, Alignment = 5, Density = 5, Consistency = 5 },
            new PocVisualScore { Screen = "inbox", Hierarchy = 2, Alignment = 2, Density = 2, Consistency = 2 },
            new PocVisualScore { Screen = "Settings", Hierarchy = 4, Alignment = 4, Density = 4, Consistency = 4 }
        });

        Assert.Equal(2, scores.Count);
        Assert.Equal(2.0, scores.Single(x => x.Screen.Equals("inbox", StringComparison.OrdinalIgnoreCase)).Overall);
    }

    private async Task SeedDesignerAsync(bool supportsVision)
    {
        await using var db = NewDb();
        var model = new AiModel { Id = Guid.NewGuid(), ModelId = "vision-model", SupportsVision = supportsVision };
        db.AiModels.Add(model);
        db.Agents.Add(new Agent { Id = Guid.NewGuid(), RoleKey = AgentRoleKey.UiUx, AiModelId = model.Id });
        await db.SaveChangesAsync();
    }

    private static PocVisualReviewer NewSut(AppDbContext db, ILlmClient llm) =>
        new(db, llm, new StubPrompts(), new ConfigurationBuilder().Build(), NullLogger<PocVisualReviewer>.Instance);

    private AppDbContext NewDb() => new(_options, new PassthroughApiKeyProtector());

    public void Dispose() => _connection.Dispose();

    private sealed class FakeLlm : ILlmClient
    {
        public PocVisualReviewResult? Result = new();

        public Task<LlmCallResult> ChatWithLogAsync(AiModel model, List<ChatMessage> messages, ModelCallLogContext logContext, Action<string>? onToken = null, CancellationToken cancellationToken = default)
            => Task.FromResult(new LlmCallResult { IsSuccess = false });

        public Task<(LlmCallResult Result, T? Value)> ChatStructuredAsync<T>(AiModel model, List<ChatMessage> messages, ModelCallLogContext logContext, Action<string>? onToken = null, CancellationToken cancellationToken = default) where T : class
            => Task.FromResult((new LlmCallResult { IsSuccess = true, Content = "{}" }, (T?)(object?)Result));
    }

    private sealed class StubPrompts : PromptTemplateService
    {
        public StubPrompts() : base(null!) { }
        public override string Get(string relativePath) => "## prompt stub";
    }
}
