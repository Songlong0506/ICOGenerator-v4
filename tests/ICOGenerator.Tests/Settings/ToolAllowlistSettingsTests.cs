using System.Text.Json.Nodes;
using ICOGenerator.Application.Settings;
using ICOGenerator.Services.Settings;
using ICOGenerator.Tests.Prompts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;
using ICOGenerator.Services.Tools;

namespace ICOGenerator.Tests.Settings;

// Chốt vị trí hai allowlist của tool agent (Commands:Allowed, AgentWorkspace:AllowedFileExtensions): trang
// Settings đọc/ghi đúng chỗ mà CommandTools/WorkspaceTools đọc.
public sealed class ToolAllowlistSettingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "icogen-allowlist-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_root, "appsettings.json");

    public ToolAllowlistSettingsTests() => Directory.CreateDirectory(_root);

    [Fact]
    public void Read_UsesSectionKeys()
    {
        var config = Config(new()
        {
            ["Commands:Allowed:0"] = "dotnet",
            ["AgentWorkspace:AllowedFileExtensions:0"] = ".cs"
        });

        Assert.Equal(["dotnet"], ToolAllowlists.ReadCommands(config));
        Assert.Equal([".cs"], ToolAllowlists.ReadFileExtensions(config));
    }

    [Fact]
    public async Task SettingsPage_RoundTripsAllowlists_AndKeepsOtherSectionKeys()
    {
        File.WriteAllText(FilePath, """
        {
          "ConnectionStrings": { "DefaultConnection": "Server=x" },
          "AgentWorkspace": { "RootPath": "/tmp/ws", "AllowedFileExtensions": [ ".cs", ".md" ] },
          "Commands": { "_note": "giữ nguyên", "TimeoutSeconds": 300, "Allowed": [ "dotnet", "git status" ] }
        }
        """);
        var (get, update) = CreateUseCases();

        var input = await get.ExecuteAsync();
        Assert.Equal("dotnet\ngit status", input.AllowedCommands);
        Assert.Equal(".cs\n.md", input.AllowedFileExtensions);

        Assert.Null(await update.ExecuteAsync(input));

        var root = JsonNode.Parse(await File.ReadAllTextAsync(FilePath))!.AsObject();
        Assert.Equal("giữ nguyên", root["Commands"]!["_note"]!.GetValue<string>());
        Assert.Equal(300, root["Commands"]!["TimeoutSeconds"]!.GetValue<int>());
        Assert.Equal("/tmp/ws", root["AgentWorkspace"]!["RootPath"]!.GetValue<string>());

        // Đọc lại bằng IConfiguration — đúng đường mà CommandTools/WorkspaceTools đi.
        var config = new ConfigurationBuilder().AddJsonFile(FilePath).Build();
        Assert.Equal(["dotnet", "git status"], ToolAllowlists.ReadCommands(config));
        Assert.Equal([".cs", ".md"], ToolAllowlists.ReadFileExtensions(config));
    }

    [Fact]
    public void RepoAppSettings_HasBothAllowlists()
    {
        var config = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(FindRepoRoot(), "appsettings.json"))
            .Build();

        Assert.Contains("dotnet", ToolAllowlists.ReadCommands(config));
        Assert.Contains(".cs", ToolAllowlists.ReadFileExtensions(config));
    }

    private static IConfiguration Config(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ICOGenerator.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Không tìm thấy gốc repo.");
    }

    private (GetAppSettingsQuery, UpdateAppSettingsUseCase) CreateUseCases()
    {
        var store = new AppSettingsFileStore(new FakeHostEnvironment { ContentRootPath = _root });
        var get = new GetAppSettingsQuery(store);
        return (get, new UpdateAppSettingsUseCase(store, get, new SavePromptVersionUseCaseTests.NullAuditLogger()));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private sealed class FakeHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "tests";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
