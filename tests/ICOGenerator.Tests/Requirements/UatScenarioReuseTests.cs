using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Prompts;
using ICOGenerator.Services.Requirements;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ICOGenerator.Tests.Requirements;

/// <summary>
/// Lượt dựng mới của POC chỉ sinh lại bộ UAT khi ĐẦU VÀO của nó đổi. Ca thật (JD Library 2, 2026-12-01): lần
/// dựng đầu chết ngay lời gọi model đầu tiên, bấm Thử lại thành lượt mới (chưa có checkpoint) và bộ UAT bị sinh
/// lại từ đúng spec cũ — thêm ~95s, ~14k token output, và có thể ra một bộ kịch bản khác.
/// </summary>
public class UatScenarioReuseTests : IDisposable
{
    private const string Spec = "# AI Design Spec\n## 6. Màn hình\n- JD List";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "uat-reuse-tests-" + Guid.NewGuid().ToString("N"));
    private readonly WorkspacePathResolver _resolver;
    private readonly Guid _projectId = Guid.NewGuid();
    private const string ProjectName = "JD Library 2";

    public UatScenarioReuseTests()
    {
        Directory.CreateDirectory(_root);
        _resolver = new WorkspacePathResolver(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["AgentWorkspace:RootPath"] = _root })
            .Build());
    }

    private UatScenarioService Service(string template = "Sinh UAT từ {{input}}") =>
        new(null!, null!, new StubPrompts(template), _resolver, null!, NullLogger<UatScenarioService>.Instance);

    private void WriteSet(string? fingerprint)
    {
        var path = Path.Combine(
            Path.GetDirectoryName(_resolver.GetMockupPath(WorkspacePathResolver.GetWorkspaceFolder(_projectId, ProjectName)))!,
            UatScenarioService.FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var set = new UatScenarioSet { SpecFingerprint = fingerprint };
        set.Scenarios.Add(new UatScenario { Title = "In JD để ký", Steps = ["Bấm «Print JD»"] });
        File.WriteAllText(path, UatScenarioService.ToJson(set));
    }

    [Fact]
    public async Task SameSpecAndPrompt_IsCurrent()
    {
        WriteSet(UatScenarioService.Fingerprint(Spec, "Sinh UAT từ {{input}}"));

        Assert.True(await Service().IsCurrentAsync(_projectId, ProjectName, Spec));
    }

    [Fact]
    public async Task ChangedSpec_IsNotCurrent()
    {
        WriteSet(UatScenarioService.Fingerprint(Spec, "Sinh UAT từ {{input}}"));

        Assert.False(await Service().IsCurrentAsync(_projectId, ProjectName, Spec + "\n- JD Library"));
    }

    // Prompt sinh UAT đổi (Prompt Studio, hoặc bản file mới) thì bộ cũ không còn là thứ prompt mới sinh ra.
    [Fact]
    public async Task ChangedPrompt_IsNotCurrent()
    {
        WriteSet(UatScenarioService.Fingerprint(Spec, "Sinh UAT từ {{input}}"));

        Assert.False(await Service("Prompt mới: {{input}}").IsCurrentAsync(_projectId, ProjectName, Spec));
    }

    // File sinh trước khi có dấu vân tay: không biết nó sinh từ spec nào ⇒ sinh lại, như hành vi cũ.
    [Fact]
    public async Task FileWithoutFingerprint_IsNotCurrent()
    {
        WriteSet(fingerprint: null);

        Assert.False(await Service().IsCurrentAsync(_projectId, ProjectName, Spec));
    }

    [Fact]
    public async Task NoFile_IsNotCurrent()
    {
        Assert.False(await Service().IsCurrentAsync(_projectId, ProjectName, Spec));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private sealed class StubPrompts(string template) : PromptTemplateService(new FakeWebHostEnvironment())
    {
        public override string Get(string relativePath) => template;
    }

    private sealed class FakeWebHostEnvironment : IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ApplicationName { get; set; } = "tests";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public string EnvironmentName { get; set; } = "Test";
    }
}
