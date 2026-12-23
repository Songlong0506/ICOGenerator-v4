using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Repositories;
using ICOGenerator.Services.Workflows.TaskHandlers;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace ICOGenerator.Tests.Artifacts;

public class BoschTemplateSeederTests
{
    // Chưa cấu hình template mà repo đích còn trống → dừng rõ ràng, nêu đủ các key thiếu, thay vì để agent
    // thiết kế và code vào một thư mục rỗng.
    [Fact]
    public async Task SeedAsync_Throws_NamingEveryMissingKey_WhenTargetsAreEmpty()
    {
        using var root = new TempDir();
        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["AgentWorkspace:RootPath"] = root.Path
        });
        var seeder = new BoschTemplateSeeder(config, new WorkspacePathResolver(config));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => seeder.SeedAsync("proj-key", CancellationToken.None));

        Assert.Contains("BoschTemplate:BackendRepoUrl", ex.Message);
        Assert.Contains("BoschTemplate:FrontendRepoUrl", ex.Message);
    }

    // Cổng duyệt hỏi trước khi chạy: chỉ thiếu khi cả template, Git URL của dự án lẫn code trên đĩa đều không có.
    [Fact]
    public void MissingTemplateKeys_OnlyNamesReposWithNoSourceAtAll()
    {
        using var root = new TempDir();
        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["AgentWorkspace:RootPath"] = root.Path,
            ["BoschTemplate:FrontendRepoUrl"] = "https://git.example.com/fe.git"
        });
        var seeder = new BoschTemplateSeeder(config, new WorkspacePathResolver(config));

        Assert.Equal(["BoschTemplate:BackendRepoUrl"], seeder.MissingTemplateKeys("proj-key", null, null));
        Assert.Empty(seeder.MissingTemplateKeys("proj-key", "https://git.example.com/be.git", null));
    }

    // Repo đích đã có code thì giữ nguyên (retry không ghi đè code agent đã sửa) và không đòi URL template.
    [Fact]
    public async Task SeedAsync_KeepsExistingCode_AndNeedsNoTemplateUrl()
    {
        using var root = new TempDir();
        var config = BuildConfig(new Dictionary<string, string?>
        {
            ["AgentWorkspace:RootPath"] = root.Path
        });
        var resolver = new WorkspacePathResolver(config);
        foreach (var folder in new[] { BoschTemplateSeeder.BackendFolderName, BoschTemplateSeeder.FrontendFolderName })
        {
            var dir = Path.Combine(resolver.GetImplementationSourcePath("proj-key"), folder);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "marker.txt"), "x");
        }

        var summary = await new BoschTemplateSeeder(config, resolver).SeedAsync("proj-key", CancellationToken.None);

        Assert.Contains("backend: skeleton đã có sẵn", summary);
        Assert.Contains("frontend: skeleton đã có sẵn", summary);
    }

    // Khung phải có từ bước Architecture (Tech Lead đọc nó), không đợi tới Implementation.
    [Theory]
    [InlineData(AgentTaskType.ArchitectureDesign, true, true)]
    [InlineData(AgentTaskType.Implementation, true, true)]
    [InlineData(AgentTaskType.PullRequest, true, false)]
    [InlineData(AgentTaskType.PocPreview, true, false)]
    [InlineData(AgentTaskType.ArchitectureDesign, false, false)]
    [InlineData(AgentTaskType.Implementation, false, false)]
    public void NeedsBoschTemplate_FromArchitectureOn_OnlyInBoschMode(AgentTaskType type, bool useBosch, bool expected) =>
        Assert.Equal(expected, AgentRunTaskHandler.NeedsBoschTemplate(type, useBosch));

    private static IConfiguration BuildConfig(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } =
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"icogen-bosch-test-{Guid.NewGuid():N}");

        public TempDir() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); }
            catch { /* best effort cleanup */ }
        }
    }
}
