using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Builds;
using ICOGenerator.Services.Poc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ICOGenerator.Tests.Builds;

/// <summary>
/// Cổng CHẠY THỬ: ứng dụng biên dịch được mà mở lên hỏng thì phải bị bắt, còn máy thiếu đồ nghề thì phải nói là CHƯA
/// kiểm. Các ca đầu-cuối dùng một app Node một file; máy không có node hoặc Chromium thì cổng trả SKIPPED và ca đó
/// không kết luận gì (đúng luật fail-open mà nó đang giữ).
/// </summary>
public class GeneratedAppRuntimeVerifierTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ico-run-" + Guid.NewGuid().ToString("N"));
    private readonly IConfiguration _config = new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Commands:Allowed:0"] = "dotnet", ["Commands:Allowed:1"] = "node" })
        .Build();

    public GeneratedAppRuntimeVerifierTests() => Directory.CreateDirectory(Path.Combine(_root, "src"));

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }

    private void Write(string name, string content)
    {
        var path = Path.Combine(_root, "src", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private void WriteNodeApp(string script)
    {
        Write("package.json", """{"scripts":{"start":"node server.js"}}""");
        Write("server.js", $$"""
            const http = require('http');
            const page = `<!doctype html><label>VIEW AS <select><option>Employee</option><option>Manager</option></select></label>
              <nav><a href="/">Requests</a></nav>
              <main><h1>Requests</h1><button id="b">Approve Request</button><p id="s">Pending request of the day</p></main>
              <script>{{script}}</script>`;
            http.createServer((q, r) => { r.setHeader('content-type', 'text/html'); r.end(page); }).listen(process.env.PORT, '127.0.0.1');
            """);
    }

    private async Task<AppRuntimeResult> VerifyAsync(params UatScenario[] scenarios)
    {
        await using var browser = new PlaywrightPocRuntimeChecker(_config, NullLogger<PlaywrightPocRuntimeChecker>.Instance);
        return await new GeneratedAppRuntimeVerifier(browser, _config, NullLogger<GeneratedAppRuntimeVerifier>.Instance)
            .VerifyAsync(_root, ["src"], scenarios, null, CancellationToken.None);
    }

    private static UatScenario ApproveScenario() => new()
    {
        Title = "Duyệt đơn",
        Steps = ["Chọn vai \"Manager\" ở VIEW AS", "Bấm «Approve Request»"],
        StepActions =
        [
            [new UatAction { Kind = "role", Target = "Manager" }],
            [new UatAction { Kind = "click", Target = "Approve Request" }]
        ]
    };

    [Fact]
    public async Task WorkingApp_IsDrivenThroughTheAcceptanceScenario()
    {
        WriteNodeApp("document.getElementById('b').onclick = () => document.getElementById('s').textContent = 'Approved';");

        var result = await VerifyAsync(ApproveScenario());

        if (result.Verdict == BuildVerdict.Skipped) return;
        Assert.True(result.Verdict == BuildVerdict.Pass, result.Report);
        Assert.Contains("RUNTIME: PASS", result.Report);
        Assert.Contains("ĐẠT — Duyệt đơn", result.Report);
    }

    [Fact]
    public async Task DeadButton_FailsTheGate_AndNamesTheStep()
    {
        WriteNodeApp("");

        var result = await VerifyAsync(ApproveScenario());

        if (result.Verdict == BuildVerdict.Skipped) return;
        Assert.True(result.Verdict == BuildVerdict.Fail, result.Report);
        Assert.Contains("Approve Request", result.Report);
    }

    // Lỗi JS ngay lúc mở trang: biên dịch sạch, server trả 200, mà người dùng thấy một trang chết.
    [Fact]
    public async Task ScriptErrorOnLoad_FailsTheGate_EvenWithoutScenarios()
    {
        WriteNodeApp("missingFunction();");

        var result = await VerifyAsync();

        if (result.Verdict == BuildVerdict.Skipped) return;
        Assert.True(result.Verdict == BuildVerdict.Fail, result.Report);
        Assert.Contains("missingFunction", result.Report);
    }

    [Fact]
    public async Task AppThatExitsOnStartup_Fails_ButMissingDatabaseServer_IsSkipped()
    {
        Write("package.json", """{"scripts":{"start":"node server.js"}}""");
        Write("server.js", "throw new Error('broken wiring');");
        var broken = await VerifyAsync();

        Write("server.js", "throw new Error('connect ECONNREFUSED 127.0.0.1:1433');");
        var noDatabase = await VerifyAsync();

        Assert.Equal(BuildVerdict.Skipped, noDatabase.Verdict);
        if (broken.Verdict == BuildVerdict.Skipped) return;
        Assert.Contains("broken wiring", broken.Report);
    }

    // Kịch bản máy bỏ chấm giữa chừng vẫn không phải là gãy, nhưng báo cáo không được kể nó như đã chấm trọn.
    [Fact]
    public void PartiallyGradedScenario_IsSaidSo_InSummaryAndReport()
    {
        var result = GeneratedAppRuntimeVerifier.Compose(new GeneratedAppPageReport(3, []),
        [
            new PocUatDriveResult("Gửi đơn", true, "4 thao tác chạy được, không lỗi"),
            new PocUatDriveResult("Duyệt đơn", true, $"1 thao tác chạy được, không lỗi; {PocCheckLine.InconclusiveFrom} bước 2 (ô không nhận giá trị)")
        ], 2);

        Assert.Equal(BuildVerdict.Pass, result.Verdict);
        Assert.Contains("2/2 acceptance scenarios run, none broke (1 only partially checked)", result.Summary);
        Assert.Contains("- ĐẠT — Gửi đơn", result.Report);
        Assert.Contains("- ĐẠT MỘT PHẦN — Duyệt đơn", result.Report);
    }

    [Fact]
    public async Task NothingRunnable_IsSkipped_NotFailed()
    {
        Write("README.md", "x");

        var result = await VerifyAsync();

        Assert.Equal(BuildVerdict.Skipped, result.Verdict);
        Assert.Contains("RUNTIME: SKIPPED", result.Report);
    }

    [Fact]
    public void LaunchPlan_FindsTheBuiltWebProject_AndIgnoresLibraries()
    {
        Write("Core/Core.csproj", """<Project Sdk="Microsoft.NET.Sdk"/>""");
        Write("Web/Web.csproj", """<Project Sdk="Microsoft.NET.Sdk.Web"/>""");
        Assert.Null(AppLaunchPlan.Find(Path.Combine(_root, "src"))); // chưa build

        Write("Web/bin/Debug/net8.0/Web.dll", "");

        var plan = AppLaunchPlan.Find(Path.Combine(_root, "src"));
        Assert.Equal("dotnet", plan!.Executable);
        Assert.Equal(Path.Combine("bin", "Debug", "net8.0", "Web.dll"), Assert.Single(plan.Arguments));
    }

    // Biến môi trường của chính ICOGenerator không được rơi vào ứng dụng do model viết.
    [Theory]
    [InlineData("ConnectionStrings__DefaultConnection", true)]
    [InlineData("ASPNETCORE_URLS", true)]
    [InlineData("OPENAI_API_KEY", true)]
    [InlineData("PATH", false)]
    [InlineData("DOTNET_ROOT", false)]
    public void HostSettings_AreNotPassedToTheGeneratedApp(string key, bool removed)
        => Assert.Equal(removed, GeneratedAppRuntimeVerifier.IsHostSetting(key));
}
