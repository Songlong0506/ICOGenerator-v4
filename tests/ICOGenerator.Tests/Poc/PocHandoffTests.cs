using System.Text.Json;
using AngleSharp.Html.Parser;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Poc;
using ICOGenerator.Services.Poc.Handoff;
using ICOGenerator.Services.Poc.Spec;
using ICOGenerator.Services.Requirements.Ux;
using ICOGenerator.Services.Tools;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ICOGenerator.Tests.Poc;

// Gói bàn giao của bản demo định dạng spec (đợt 6): khoá khối ổn định trên HTML, đặc tả UI tất định, token, bản đồ
// component, chốt bản đã duyệt / gỡ khi dựng lại, khối prompt cho Architecture/Implementation, và việc giữ đặc tả
// cũ khi dựng lại bản demo. Dùng chung bản thiết kế mẫu "Leave Desk" của PocScreenSpecTests.
public sealed class PocHandoffTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "poc-handoff-tests-" + Guid.NewGuid().ToString("N"));

    private static PocSpecModel Model() => new(PocScreenSpecTests.Blueprint());

    private static PocScreenSpec Spec(string json = PocScreenSpecTests.Data) =>
        PocSpecStore.Parse(json, out var error) ?? throw new InvalidOperationException(error);

    // ---------------------------------------------------------------- khoá khối

    [Fact]
    public void Render_WrapsEveryBlock_InAnAnchorWithItsKey()
    {
        var rendering = PocSpecRenderer.Render(Model(), Spec());
        var doc = new HtmlParser().ParseDocument("<!doctype html><html><body>" + rendering.Content + "</body></html>");

        var wrappers = doc.QuerySelectorAll("[data-poc-block]");
        Assert.Equal(rendering.Blocks.Count, wrappers.Length);
        Assert.Equal(rendering.Blocks.Select(b => b.Key), wrappers.Select(w => w.GetAttribute("data-poc-block")));
        Assert.All(wrappers, w => Assert.Equal("poc-block", w.ClassName));
        Assert.Equal(rendering.Blocks.Count, rendering.Blocks.Select(b => b.Key).Distinct().Count());

        // Khối có id ⇒ khoá = <màn>-<id>, và là id của phần tử chính bên trong như trước.
        var chart = Assert.Single(wrappers, w => w.GetAttribute("data-poc-block") == "overview-by-status");
        Assert.Equal("chart", chart.GetAttribute("data-poc-block-type"));
        Assert.NotNull(chart.QuerySelector("#overview-by-status"));
    }

    [Fact]
    public void Render_DescribesEachBlock_WithTheFieldsItShows()
    {
        var rendering = PocSpecRenderer.Render(Model(), Spec());

        var table = Assert.Single(rendering.Blocks, b => b.Screen == "My Requests" && b.Type == PocBlockType.Table);
        Assert.Equal("Leave Request", table.Object);
        Assert.Contains("Leave Type", table.Fields);
        Assert.Contains("Status", table.Fields);
        Assert.Equal(10, table.PageSize);
        Assert.Contains(rendering.Blocks, b => b.Screen == "Overview" && b.Type == PocBlockType.Kpis);
    }

    [Fact]
    public void Render_WithAnchors_IsStillDeterministic()
    {
        Assert.Equal(PocSpecRenderer.Render(Model(), Spec()).Content, PocSpecRenderer.Render(Model(), Spec()).Content);
    }

    [Theory]
    [InlineData("[data-poc-block=\"my-requests-reqs\"] > div > table", "my-requests-reqs")]
    [InlineData("[data-poc-block=\"overview-by-status\"] #overview-by-status > svg", "overview-by-status")]
    [InlineData("#pocContent > section:nth-of-type(2)", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void BlockAnchor_ReadsTheKeyFromAnAnnotatorSelector(string? selector, string? expected)
    {
        Assert.Equal(expected, PocBlockAnchor.FromSelector(selector));
    }

    [Fact]
    public void CommentDigest_NamesTheBlockOfAPinnedNote()
    {
        var sb = new System.Text.StringBuilder();
        PocCommentDigest.AppendBullets(sb, new[]
        {
            new PocComment { PageView = "Overview", ElementPath = "[data-poc-block=\"overview-by-status\"] > div", Comment = "Use a bar chart" }
        });

        Assert.Contains("[Màn hình \"Overview\"] [Khối `overview-by-status`] ", sb.ToString());
    }

    [Fact]
    public void Validator_WarnsAboutBlocksWithoutAnId()
    {
        var validation = PocSpecValidator.Validate(Model(), Spec());

        Assert.True(validation.Ok);
        Assert.Contains(validation.Warnings, w => w.Contains("Screen 'Overview'") && w.Contains("have no 'id'"));
    }

    // ---------------------------------------------------------------- token

    [Fact]
    public void Tokens_OfTheRealShell_ResolveVarReferences_AndSkipBootstrapAliases()
    {
        var tokens = PocDesignTokens.Parse(File.ReadAllText(Path.Combine(PocShell.DirectoryPath(RepoRoot()), "styles", "tokens.css")));

        Assert.True(PocDesignTokens.ExportedCount(tokens) >= 20);
        Assert.All(tokens.Where(t => t.Value.Contains("var(--")), t => Assert.DoesNotContain("var(--poc", t.Resolved));
        Assert.Contains(tokens, t => t.Group.Length > 0);

        var css = PocDesignTokens.ToCss(tokens, "9.9");
        var scss = PocDesignTokens.ToScss(tokens, "9.9");
        Assert.DoesNotContain("--bs-", css);
        Assert.DoesNotContain("$bs-", scss);
        Assert.Contains("$poc-tokens", scss);
        using var json = JsonDocument.Parse(PocDesignTokens.ToJson(tokens, "9.9"));
        Assert.Equal(JsonValueKind.Object, json.RootElement.ValueKind);
    }

    [Fact]
    public void Tokens_ResolveNestedReferences_AndKeepUnknownOnes()
    {
        var tokens = PocDesignTokens.Parse("""
            :root {
              /* -- Colour -- */
              --poc-blue: #007bc0;
              --poc-primary: var(--poc-blue);
              --poc-link: var(--poc-primary);
              --poc-odd: var(--nowhere, 4px);
              --poc-lost: var(--nowhere);
              --bs-primary: var(--poc-blue);
            }
            """);

        var byName = tokens.ToDictionary(t => t.Name, t => t);
        Assert.Equal("#007bc0", byName["--poc-link"].Resolved);
        Assert.Equal("4px", byName["--poc-odd"].Resolved);
        Assert.Equal("var(--nowhere)", byName["--poc-lost"].Resolved);
        Assert.Equal("Colour", byName["--poc-blue"].Group);
        Assert.Equal(5, PocDesignTokens.ExportedCount(tokens));
    }

    // ---------------------------------------------------------------- đặc tả UI

    [Fact]
    public void UiSpec_ListsRoutesFieldsMessagesActionsStatesAndBlockKeys()
    {
        var model = Model();
        var spec = Spec();
        var rendering = PocSpecRenderer.Render(model, spec);

        var markdown = PocUiSpecWriter.Write(new PocUiSpecInput(model, spec, rendering, "Leave Desk", "3.0", null, new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc)));

        Assert.Contains("/approval-queue", markdown);
        Assert.Contains("Days must be between 0.5 and 30.", markdown);   // câu lỗi đúng như form của bản demo
        Assert.Contains("Approve", markdown);
        Assert.Contains("Manager", markdown);
        Assert.Contains("overview-by-status", markdown);                // khoá khối = data-poc-block
        Assert.Contains("Loading", markdown);
        Assert.Contains("No access", markdown);
        Assert.Contains("has not been approved yet", markdown);
        Assert.DoesNotContain("{0}", markdown);
    }

    [Fact]
    public void UiSpec_IsDeterministic()
    {
        var model = Model();
        var spec = Spec();
        var at = new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc);
        string Write() => PocUiSpecWriter.Write(new PocUiSpecInput(model, spec, PocSpecRenderer.Render(model, spec), "Leave Desk", "3.0", at, at));

        Assert.Equal(Write(), Write());
    }

    // ---------------------------------------------------------------- gói

    [Fact]
    public void Compose_WritesEveryTextFile_AndTheComponentMapIsValid()
    {
        var service = NewService(out _, out _);

        var files = service.Compose(Model(), Spec(), "Leave Desk", null, DateTime.UtcNow);

        foreach (var name in new[]
                 {
                     PocHandoffService.ReadmeFile, PocHandoffService.UiSpecMarkdownFile, PocHandoffService.UiSpecHtmlFile,
                     PocHandoffService.ScreenSpecFile, PocHandoffService.TokensCssFile, PocHandoffService.TokensScssFile,
                     PocHandoffService.TokensJsonFile, PocHandoffService.ComponentMapFile
                 })
            Assert.True(files.Text.ContainsKey(name), name);

        using var map = JsonDocument.Parse(files.Text[PocHandoffService.ComponentMapFile]);
        var components = map.RootElement.GetProperty("components").EnumerateArray()
            .Select(c => c.GetProperty("poc").GetString()).ToList();
        foreach (var type in new[] { "table", "form", "detail", "kpis", "chart", "wizard", "alert" })
            Assert.Contains(type, components);

        Assert.StartsWith("<!DOCTYPE html>", files.Text[PocHandoffService.UiSpecHtmlFile]);
        Assert.Contains("<table>", files.Text[PocHandoffService.UiSpecHtmlFile]);
    }

    [Fact]
    public void Compose_TheHtmlSpecShowsRawHtmlInTheDataAsText()
    {
        var service = NewService(out _, out _);
        var json = PocScreenSpecTests.Data.Replace("All requests of the plant", "<img src=x onerror=alert(1)>");

        var html = service.Compose(Model(), Spec(json), "Leave Desk", null, DateTime.UtcNow).Text[PocHandoffService.UiSpecHtmlFile];

        Assert.DoesNotContain("<img src=x", html);
    }

    [Fact]
    public async Task Build_Lock_Clear_FollowTheApprovedSpec()
    {
        var service = NewService(out var project, out var workspace);
        await PocSpecStore.WriteAsync(Path.Combine(workspace, PocSpecStore.RelativePath), Spec(), default);
        await File.WriteAllTextAsync(Path.Combine(workspace, PocTemplate.MockupRelativePath), "<html>demo</html>");

        var draft = await service.BuildAsync(project.Id, project.Name);
        Assert.NotNull(draft);
        Assert.False(draft!.Approved);
        Assert.Contains(PocHandoffService.UiSpecDocxFile, draft.Files);
        Assert.Contains(PocHandoffService.DemoFile, draft.Files);
        Assert.Contains(draft.Screens, s => s.Name == "Approval Queue" && s.Route == "/approval-queue" && s.Blocks > 0);

        var locked = await service.LockApprovedAsync(project.Id, project.Name);
        Assert.True(locked!.Approved);
        Assert.True(File.Exists(Path.Combine(workspace, PocHandoffService.ApprovedSpecRelativePath)));

        // Sau khi duyệt, đặc tả hiện tại đổi (vd. vòng sửa ngoài luồng) ⇒ gói vẫn theo bản đã duyệt.
        var changed = PocScreenSpecTests.Data.Replace("All requests of the plant", "Changed after approval");
        await PocSpecStore.WriteAsync(Path.Combine(workspace, PocSpecStore.RelativePath), Spec(changed), default);
        await service.BuildAsync(project.Id, project.Name);
        var uiSpec = await File.ReadAllTextAsync(Path.Combine(service.FolderPath(project.Id, project.Name), PocHandoffService.UiSpecMarkdownFile));
        Assert.DoesNotContain("Changed after approval", uiSpec);
        Assert.Contains("APPROVED", uiSpec);

        service.ClearApproval(project.Id, project.Name);
        Assert.False(File.Exists(Path.Combine(workspace, PocHandoffService.ApprovedSpecRelativePath)));
        Assert.False(Directory.Exists(service.FolderPath(project.Id, project.Name)));
    }

    [Fact]
    public async Task EnsureCurrent_BuildsOnce_AndAgainOnlyWhenTheSpecChanges()
    {
        var service = NewService(out var project, out var workspace);
        var specPath = Path.Combine(workspace, PocSpecStore.RelativePath);
        Assert.False(await service.EnsureCurrentAsync(project.Id, project.Name)); // chưa có đặc tả ⇒ không có gói

        await PocSpecStore.WriteAsync(specPath, Spec(), default);
        Assert.True(await service.EnsureCurrentAsync(project.Id, project.Name));
        var readme = Path.Combine(service.FolderPath(project.Id, project.Name), PocHandoffService.ReadmeFile);
        var built = File.GetLastWriteTimeUtc(readme);

        Assert.True(await service.EnsureCurrentAsync(project.Id, project.Name));
        Assert.Equal(built, File.GetLastWriteTimeUtc(readme));

        File.SetLastWriteTimeUtc(specPath, built.AddMinutes(1));
        Assert.True(await service.EnsureCurrentAsync(project.Id, project.Name));
        Assert.NotEqual(built, File.GetLastWriteTimeUtc(readme));
    }

    [Fact]
    public async Task Build_WithoutAScreenSpec_HasNothingToHandOff()
    {
        var service = NewService(out var project, out _);

        Assert.Null(await service.BuildAsync(project.Id, project.Name));
        Assert.Null(await service.LockApprovedAsync(project.Id, project.Name));
    }

    [Fact]
    public void PromptBlock_IsEmptyWithoutAPackage_AndTellsEachStepWhatToDo()
    {
        Assert.Equal(string.Empty, PocHandoffService.BuildPromptBlock(null, AgentTaskType.Implementation));

        var package = new PocHandoffPackage(PocHandoffService.FolderRelativePath, true, DateTime.UtcNow,
            new[] { new PocHandoffScreen("Approval Queue", "/approval-queue", 2) }, Array.Empty<string>());
        var architecture = PocHandoffService.BuildPromptBlock(package, AgentTaskType.ArchitectureDesign);
        var implementation = PocHandoffService.BuildPromptBlock(package, AgentTaskType.Implementation);

        Assert.Contains("POC ĐÃ DUYỆT", architecture);
        Assert.Contains("04_Implementation/handoff/ui-spec.md", architecture);
        Assert.Contains("package.json", architecture);
        Assert.Contains("Approval Queue → `/approval-queue`", architecture);
        Assert.Contains("cây route", architecture);
        Assert.DoesNotContain("cây route", implementation);
        Assert.Contains("bàn giao cuối", implementation);
    }

    [Fact]
    public async Task ApprovingThePocGate_LocksTheSpec_AndBuildsThePackage()
    {
        var service = NewService(out var project, out var workspace, out var db);
        await PocSpecStore.WriteAsync(Path.Combine(workspace, PocSpecStore.RelativePath), Spec(), default);
        var model = new AiModel { ModelId = "m", Endpoint = "http://localhost", ApiKey = "" };
        db.AiModels.Add(model);
        db.Agents.Add(new Agent { RoleKey = AgentRoleKey.BusinessAnalyst, AiModelId = model.Id });
        var run = new WorkflowRun { ProjectId = project.Id, Status = WorkflowRunStatus.WaitingForHuman, CurrentStage = WorkflowStageKey.PocPreview };
        db.WorkflowRuns.Add(run);
        await db.SaveChangesAsync();

        var result = await new ICOGenerator.Application.Workflows.ApproveStageUseCase(db, new ProjectArtifactCatalog(), service)
            .ExecuteAsync(project.Id, run.Id);

        Assert.Equal(ICOGenerator.Application.Workflows.ApproveStageResult.Advanced, result);
        Assert.True(File.Exists(Path.Combine(workspace, PocHandoffService.ApprovedSpecRelativePath)));
        Assert.True(File.Exists(Path.Combine(service.FolderPath(project.Id, project.Name), PocHandoffService.UiSpecDocxFile)));
    }

    // ---------------------------------------------------------------- giữ đặc tả khi dựng lại

    [Fact]
    public async Task Seed_WithCarryOver_KeepsWhatStillFitsTheDesign_AndDropsTheRest()
    {
        var (tools, workspace) = NewTools();
        tools.SetPocBlueprint(PocScreenSpecTests.Blueprint());
        var previous = Spec();
        previous.Screens.Add(new PocScreen { Screen = "Payroll" });                     // màn đã bị bỏ khỏi thiết kế
        previous.Data["Holiday"] = new List<Dictionary<string, JsonElement>>();          // đối tượng đã bị bỏ
        await PocSpecStore.WriteAsync(Path.Combine(workspace, PocSpecStore.RelativePath), previous, default);

        Assert.True(await tools.SeedPocScreensAsync("Leave Desk", carryOver: true));

        var carried = PocSpecStore.Parse(await tools.GetPocScreens(), out _)!;
        Assert.Equal(new[] { "Overview" }, carried.Screens.Select(s => s.Screen));
        Assert.Equal(new[] { "Leave Type", "Leave Request" }, carried.Data.Keys);
        Assert.Equal(1, tools.CarriedPocScreens);
        Assert.Equal(2, tools.CarriedPocObjects);
        Assert.Equal("by-status", carried.Screens[0].Blocks.Single(b => b.Type == PocBlockType.Chart).Id);
    }

    [Fact]
    public async Task Seed_WithoutCarryOver_StartsFromAnEmptySpec()
    {
        var (tools, workspace) = NewTools();
        tools.SetPocBlueprint(PocScreenSpecTests.Blueprint());
        await PocSpecStore.WriteAsync(Path.Combine(workspace, PocSpecStore.RelativePath), Spec(), default);

        Assert.True(await tools.SeedPocScreensAsync("Leave Desk"));

        var spec = PocSpecStore.Parse(await tools.GetPocScreens(), out _)!;
        Assert.Empty(spec.Screens);
        Assert.Empty(spec.Data);
        Assert.Equal(0, tools.CarriedPocScreens + tools.CarriedPocObjects);
    }

    // ---------------------------------------------------------------- dựng

    private PocHandoffService NewService(out Project project, out string workspace) => NewService(out project, out workspace, out _);

    private PocHandoffService NewService(out Project project, out string workspace, out AppDbContext db)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["AgentWorkspace:RootPath"] = _root })
            .Build();
        var paths = new WorkspacePathResolver(configuration);

        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        _connections.Add(connection);
        db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options, new PassthroughApiKeyProtector());
        _contexts.Add(db);
        db.Database.EnsureCreated();

        var catalog = new ProjectArtifactCatalog();
        project = new Project { Name = "Leave Desk" };
        db.Projects.Add(project);
        db.ProjectDocuments.Add(new ProjectDocument
        {
            ProjectId = project.Id,
            Folder = "02_Design",
            FileName = catalog.AiDesignSpec.FileName,
            Content = "# spec",
            UxBlueprintSnapshot = UxBlueprintBuilder.Serialize(PocScreenSpecTests.Blueprint())
        });
        db.SaveChanges();

        workspace = paths.GetProjectWorkspacePath(WorkspacePathResolver.GetWorkspaceFolder(project.Id, project.Name));
        Directory.CreateDirectory(Path.Combine(workspace, "04_Implementation"));
        return new PocHandoffService(new PocBlueprintSource(db, catalog), paths, PocShell.DirectoryPath(RepoRoot()),
            NullLogger<PocHandoffService>.Instance);
    }

    private (PocTools Tools, string Workspace) NewTools()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AgentWorkspace:RootPath"] = _root,
                ["Poc:VisualCheck:Enabled"] = "false"
            })
            .Build();
        var workspaceTools = new WorkspaceTools(configuration, new WorkspacePathResolver(configuration));
        var tools = new PocTools(workspaceTools, new SkippedRuntime(),
            new PocVisualReviewer(null!, null!, null!, configuration, NullLogger<PocVisualReviewer>.Instance));
        var workspace = Path.Combine(_root, "ws");
        workspaceTools.SetWorkspacePath(workspace);
        var mockup = workspaceTools.GetSafeFullPath(PocTemplate.MockupRelativePath);
        Assert.True(PocDemoSeeder.SeedAsync(PocDemoSeeder.ShellDirectory(RepoRoot()), Path.GetDirectoryName(mockup)!).GetAwaiter().GetResult());
        return (tools, workspace);
    }

    private readonly List<SqliteConnection> _connections = new();
    private readonly List<AppDbContext> _contexts = new();

    public void Dispose()
    {
        foreach (var db in _contexts) db.Dispose();
        foreach (var connection in _connections) connection.Dispose();
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ICOGenerator.csproj")))
                return dir.FullName;
        }

        throw new DirectoryNotFoundException("Không tìm thấy repo root từ " + AppContext.BaseDirectory);
    }

    private sealed class SkippedRuntime : IPocRuntimeChecker
    {
        public Task<PocRuntimeReport> CheckAsync(string pocHtmlPath, bool captureScreenshots = false,
            IReadOnlyList<UatScenario>? uatScenarios = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(PocRuntimeReport.Skipped("tắt trong test"));
    }
}
