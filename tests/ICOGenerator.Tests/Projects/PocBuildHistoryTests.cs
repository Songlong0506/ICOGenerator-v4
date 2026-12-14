using ICOGenerator.Application.Projects;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Requirements;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using ICOGenerator.Application.Poc;
using ICOGenerator.Services.Poc;

namespace ICOGenerator.Tests.Projects;

// Tab «Build history» của trang POC Review: mỗi vòng dựng phải tự nói nó khác vòng trước ở đâu — ghi chú
// nào vòng đó mang đi, màn hình nào thêm/bỏ, Developer bàn giao gì — để dev khỏi mở hai bản ra so bằng mắt.
public class PocBuildHistoryTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly string _root;
    private readonly WorkspacePathResolver _resolver;
    private readonly Guid _projectId = Guid.NewGuid();
    private readonly Guid _runId = Guid.NewGuid();
    private readonly Guid _agentId = Guid.NewGuid();

    public PocBuildHistoryTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;

        _root = Path.Combine(Path.GetTempPath(), "poc-history-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _resolver = new WorkspacePathResolver(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["AgentWorkspace:RootPath"] = _root })
            .Build());

        using var db = NewDb();
        db.Database.EnsureCreated();
        db.Projects.Add(new Project { Id = _projectId, Name = "Nghỉ phép" });
        var modelId = Guid.NewGuid();
        db.AiModels.Add(new AiModel { Id = modelId, ModelId = "dev-model" });
        db.Agents.Add(new Agent { Id = _agentId, RoleKey = AgentRoleKey.Developer, AiModelId = modelId });
        db.WorkflowRuns.Add(new WorkflowRun { Id = _runId, ProjectId = _projectId, CurrentStage = WorkflowStageKey.PocPreview });
        db.SaveChanges();
    }

    public void Dispose()
    {
        _connection.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { /* best-effort */ }
    }

    private AppDbContext NewDb() => new(_options, new PassthroughApiKeyProtector());

    private string Folder => WorkspacePathResolver.GetWorkspaceFolder(_projectId, "Nghỉ phép");

    private Guid Build(AppDbContext db, string? revisionFeedback, string output, params string[] screens)
    {
        var task = new AgentTask
        {
            WorkflowRunId = _runId, ProjectId = _projectId, AgentId = _agentId, Type = AgentTaskType.PocPreview,
            Status = AgentTaskStatus.Completed, Input = "spec", RevisionFeedback = revisionFeedback, Output = output
        };
        db.AgentTasks.Add(task);
        db.SaveChanges();

        var mockup = _resolver.GetMockupPath(Folder);
        Directory.CreateDirectory(Path.GetDirectoryName(mockup)!);
        File.WriteAllText(mockup, "<html><body>"
            + string.Join("", screens.Select(s => $"<section class=\"page-view\" data-view=\"{s}\">x</section>"))
            + "</body></html>");
        PocSnapshots.TryCapture(_resolver.GetProjectWorkspacePath(Folder), mockup, task.Id);
        return task.Id;
    }

    private Task<PocReviewPage?> Query(AppDbContext db) =>
        new GetPocReviewQuery(db, _resolver,
                new UatScenarioService(db, null!, null!, _resolver, null!, NullLogger<UatScenarioService>.Instance),
                new ProjectArtifactCatalog())
            .ExecuteAsync(_projectId);

    [Fact]
    public async Task EachRound_ListsItsNotes_ScreenDiff_AndDeveloperReport()
    {
        using var db = NewDb();
        Build(db, null, "Built the first version.", "Login", "Leave list");
        var revision = Build(db, "Fix the button", "Renamed the Save button; added Approvals.", "Login", "Leave list", "Approvals");

        db.PocComments.AddRange(
            new PocComment { ProjectId = _projectId, PageView = "Login", ElementLabel = "Save", Comment = "Rename to Submit",
                Status = PocCommentStatus.Addressed, RevisionTaskId = revision },
            // Bị mở lại sau vòng sửa ("vẫn chưa đạt") — dev phải thấy lần sửa ấy chưa ăn.
            new PocComment { ProjectId = _projectId, PageView = "Leave list", Comment = "Need an approvals screen",
                Status = PocCommentStatus.Open, RevisionTaskId = revision });
        db.SaveChanges();

        var page = await Query(db);
        var rounds = page!.Versions.Rounds;

        Assert.Equal(2, rounds.Count);
        Assert.Equal(PocBuildRoundKind.Build, rounds[0].Kind);
        Assert.Null(rounds[0].PreviousVersion);

        var latest = rounds[1];
        Assert.Equal(PocBuildRoundKind.Revision, latest.Kind);
        Assert.Equal(1, latest.PreviousVersion);
        Assert.Equal(["Approvals"], latest.ScreenDiff.AddedScreens);
        Assert.Equal(2, latest.Notes.Count);
        Assert.Contains(latest.Notes, n => n.Comment == "Need an approvals screen" && n.ReopenedLater);
        Assert.Contains(latest.Notes, n => n.Comment == "Rename to Submit" && !n.ReopenedLater);
        // Có ghi chú ⇒ không in lại RevisionFeedback (chỉ là bản gom của chính các ghi chú).
        Assert.Null(latest.TypedFeedback);
        Assert.Equal("Renamed the Save button; added Approvals.", latest.DeveloperReport);
    }

    // Vòng sửa từ góp ý gõ tay ở cổng duyệt (không có ghi chú ghim) vẫn phải nói được "đã yêu cầu gì".
    [Fact]
    public async Task RevisionWithoutPinnedNotes_ShowsTypedFeedback()
    {
        using var db = NewDb();
        Build(db, null, "v1", "Login");
        Build(db, "Make the header blue", "Header is blue now.", "Login");

        var latest = (await Query(db))!.Versions.Rounds[^1];

        Assert.Empty(latest.Notes);
        Assert.Equal("Make the header blue", latest.TypedFeedback);
        Assert.False(latest.ScreenDiff.HasChanges);
    }

    // Một vòng thì không có gì để so ⇒ không có lịch sử (view ẩn hẳn tab).
    [Fact]
    public async Task SingleRound_HasNoHistory()
    {
        using var db = NewDb();
        Build(db, null, "v1", "Login");

        Assert.Empty((await Query(db))!.Versions.Rounds);
    }
}
