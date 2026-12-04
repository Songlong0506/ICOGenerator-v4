using ICOGenerator.Application.DebugInspection;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Services.Artifacts;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace ICOGenerator.Tests.DebugInspection;

// Các query của endpoint MCP debug: chỉ đọc, phân trang theo ký tự, và KHÔNG BAO GIỜ trả bí mật của dự án
// (token Git, user:pass trong URL, file .env/.git trong workspace, file đi vòng qua symlink).
public class DebugInspectionQueryTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly string _root;
    private readonly WorkspacePathResolver _paths;
    private readonly Project _project = new()
    {
        Id = Guid.NewGuid(),
        Name = "Leave App",
        GitAccessToken = "SECRET-GIT-TOKEN",
        GitUsername = "bob",
        BackendGitUrl = "https://bob:pat123@bitbucket.local/team/app.git",
        RequirementCoverageMap = new string('x', 50),
    };

    public DebugInspectionQueryTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;

        _root = Path.Combine(Path.GetTempPath(), "debug-mcp-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _paths = new WorkspacePathResolver(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["AgentWorkspace:RootPath"] = _root })
            .Build());

        using var db = NewDb();
        db.Database.EnsureCreated();
        var model = new AiModel { Id = Guid.NewGuid(), ModelId = "m" };
        var agent = new Agent { Id = Guid.NewGuid(), AiModelId = model.Id };
        db.AiModels.Add(model);
        db.Agents.Add(agent);
        db.Projects.Add(_project);
        db.AgentConversations.Add(new AgentConversation
        {
            ProjectId = _project.Id, AgentId = agent.Id, Role = "user", Message = new string('m', 100),
            CreatedAt = DateTime.UtcNow.AddMinutes(-2),
        });
        db.AgentConversations.Add(new AgentConversation
        {
            ProjectId = _project.Id, AgentId = agent.Id, Role = "assistant", Message = "archived",
            ArchivedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow.AddMinutes(-1),
        });
        db.AgentModelCallLogs.Add(new AgentModelCallLog
        {
            ProjectId = _project.Id, AgentId = agent.Id, Purpose = "BAChat", PromptTokens = 100, CompletionTokens = 10,
            DurationMs = 200, IsSuccess = true,
        });
        db.AgentModelCallLogs.Add(new AgentModelCallLog
        {
            ProjectId = _project.Id, AgentId = agent.Id, Purpose = "BAChat", PromptTokens = 300, CompletionTokens = 30,
            DurationMs = 400, IsSuccess = false,
        });
        db.SaveChanges();
    }

    [Fact]
    public async Task Overview_NeverReturnsGitCredentials_AndAggregatesModelCalls()
    {
        await using var db = NewDb();
        var overview = await new GetDebugProjectOverviewQuery(db, _paths).ExecuteAsync(_project.Id);

        Assert.NotNull(overview);
        Assert.True(overview!.HasGitToken);
        Assert.Equal("https://bitbucket.local/team/app.git", overview.BackendGitUrl);
        var json = System.Text.Json.JsonSerializer.Serialize(overview);
        Assert.DoesNotContain("SECRET-GIT-TOKEN", json);
        Assert.DoesNotContain("pat123", json);

        var stats = Assert.Single(overview.ModelCallsByPurpose);
        Assert.Equal(("BAChat", 2, 1, 400L, 40L, 300L), (stats.Purpose, stats.Calls, stats.Failed, stats.PromptTokens, stats.CompletionTokens, stats.AvgDurationMs));
        Assert.Equal(50, overview.StateFieldSizes[nameof(Project.RequirementCoverageMap)]);
        Assert.Equal(2, overview.Conversation.Messages);
        Assert.Equal(1, overview.Conversation.ArchivedMessages);
    }

    [Fact]
    public async Task ProjectState_OnlyAllowlistedFields_AndPagesByCharacters()
    {
        await using var db = NewDb();
        var query = new GetDebugProjectStateQuery(db);

        Assert.Null(await query.ExecuteAsync(_project.Id, nameof(Project.GitAccessToken), 0, 100));

        var first = await query.ExecuteAsync(_project.Id, "requirementcoveragemap", 0, 20);
        Assert.Equal((50, 20, 20), (first!.TotalChars, first.ReturnedChars, first.NextOffset));
        var last = await query.ExecuteAsync(_project.Id, "RequirementCoverageMap", 40, 20);
        Assert.Equal((10, (int?)null), (last!.ReturnedChars, last.NextOffset));
    }

    [Fact]
    public async Task Conversation_HidesArchivedByDefault_AndTruncatesMessages()
    {
        await using var db = NewDb();
        var query = new GetDebugConversationQuery(db);

        var page = await query.ExecuteAsync(_project.Id, skip: 0, take: 50, includeArchived: false, maxCharsPerMessage: 10);
        var message = Assert.Single(page.Messages);
        Assert.Equal(100, message.MessageChars);
        Assert.StartsWith(new string('m', 10) + "…", message.Message);

        var all = await query.ExecuteAsync(_project.Id, 0, 50, includeArchived: true, maxCharsPerMessage: 100);
        Assert.Equal(2, all.Total);
    }

    [Fact]
    public async Task WorkspaceFiles_HideVcsAndSecrets_AndRejectEscapes()
    {
        var workspace = _paths.GetProjectWorkspacePath(WorkspacePathResolver.GetWorkspaceFolder(_project.Id, _project.Name));
        Write(workspace, "04_Implementation/poc-demo.html", "<html>" + new string('p', 30) + "</html>");
        Write(workspace, "04_Implementation/src/.env", "SECRET=1");
        Write(workspace, "04_Implementation/src/.git/config", "url=https://token@x");
        Write(workspace, "04_Implementation/src/node_modules/a/index.js", "x");
        Write(workspace, "04_Implementation/src/certs/server.pfx", "x");
        Write(_root, "outside.txt", "outside");

        await using var db = NewDb();
        var access = new DebugWorkspaceAccess(db, _paths);

        var listing = await new ListDebugWorkspaceFilesQuery(access).ExecuteAsync(_project.Id, null, null);
        Assert.Equal(["04_Implementation/poc-demo.html"], listing!.Files.Select(f => f.Path));

        var read = new ReadDebugWorkspaceFileQuery(access);
        var poc = await read.ExecuteAsync(_project.Id, null, "04_Implementation/poc-demo.html", offset: 0, maxChars: 6);
        Assert.Equal(("<html>", 6), (poc.Content!.Text, poc.Content.NextOffset));

        foreach (var blocked in new[] { "04_Implementation/src/.env", "04_Implementation/src/.git/config", "../outside.txt", "04_Implementation/src/certs/server.pfx" })
        {
            var result = await read.ExecuteAsync(_project.Id, null, blocked, 0, 100);
            Assert.NotNull(result.Error);
            Assert.Null(result.Content);
        }
    }

    [Fact]
    public async Task WorkspaceFiles_RejectPathThroughSymlinkedDirectory()
    {
        var workspace = _paths.GetProjectWorkspacePath(WorkspacePathResolver.GetWorkspaceFolder(_project.Id, _project.Name));
        Directory.CreateDirectory(workspace);
        Write(_root, "elsewhere/secret.txt", "secret");
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(workspace, "link"), Path.Combine(_root, "elsewhere"));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return; // Windows không có quyền tạo symlink: không kiểm được ở máy này.
        }

        await using var db = NewDb();
        var access = new DebugWorkspaceAccess(db, _paths);
        var result = await new ReadDebugWorkspaceFileQuery(access).ExecuteAsync(_project.Id, null, "link/secret.txt", 0, 100);

        Assert.NotNull(result.Error);
        Assert.Null(result.Content);
        var listing = await new ListDebugWorkspaceFilesQuery(access).ExecuteAsync(_project.Id, null, null);
        Assert.DoesNotContain(listing!.Files, f => f.Path.Contains("secret"));
    }

    private static void Write(string root, string relative, string content)
    {
        var full = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    private AppDbContext NewDb() => new(_options, new PassthroughApiKeyProtector());

    public void Dispose()
    {
        _connection.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { /* thư mục tạm */ }
    }
}
