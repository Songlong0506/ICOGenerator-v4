using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Common;
using ICOGenerator.Services.Poc;
using ICOGenerator.Services.Tools;

namespace ICOGenerator.Services.Builds;

/// <summary>Kết quả chạy thử ứng dụng: kết luận, báo cáo markdown và một dòng cho mốc tiến độ.</summary>
public sealed record AppRuntimeResult(BuildVerdict Verdict, string Report, string Summary);

/// <summary>
/// CHẠY THỬ ứng dụng vừa sinh, ngay sau khi nó biên dịch sạch: khởi động thật, mở từng trang trên menu, rồi lái đúng
/// bộ kịch bản nghiệm thu (UAT) mà bản POC đã phải đạt.
/// <para>
/// Vì sao biên dịch được là chưa đủ: bản POC được bấm thử từng kịch bản trước khi tới tay người dùng, còn code thật
/// trước đây chỉ bị hỏi "có build không" — một ứng dụng mở lên trắng trang vẫn PASS, và Developer thường tự ghi trong
/// bàn giao rằng "giao diện chưa mở trên trình duyệt".
/// </para>
/// <para>
/// Mỗi kịch bản chạy trên MỘT BẢN SAO riêng trong thư mục tạm, không kèm file database: ứng dụng tự tạo lại dữ liệu
/// mẫu, nên kịch bản trước không làm bẩn dữ liệu của kịch bản sau và workspace của dự án không bị đụng tới.
/// </para>
/// <para>
/// FAIL-OPEN như cổng biên dịch: không dò ra ứng dụng web, máy không có trình duyệt, ứng dụng cần một máy chủ
/// database không có ở đây ⇒ SKIPPED. Chỉ FAIL khi đã đo được: ứng dụng tự thoát lúc khởi động, trang ném lỗi, hoặc
/// một kịch bản gãy khi mọi thao tác trước đó đều làm được (luật của <see cref="UatScenarioDrive"/>).
/// </para>
/// </summary>
public class GeneratedAppRuntimeVerifier
{
    private const int Parallelism = 3;
    private const long MaxCopyBytes = 400L * 1024 * 1024;
    private const int MaxLogChars = 20_000;
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan TotalTimeout = TimeSpan.FromMinutes(8);

    private readonly IGeneratedAppBrowser _browser;
    private readonly IConfiguration _configuration;
    private readonly ILogger<GeneratedAppRuntimeVerifier> _logger;

    public GeneratedAppRuntimeVerifier(
        IGeneratedAppBrowser browser, IConfiguration configuration, ILogger<GeneratedAppRuntimeVerifier> logger)
    {
        _browser = browser;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task<AppRuntimeResult> VerifyAsync(
        string workspaceRoot, IReadOnlyList<string> sourceFolders, IReadOnlyList<UatScenario> scenarios,
        Action<string, string, string?>? onProgress, CancellationToken cancellationToken)
    {
        if (!_configuration.GetValue("Commands:AppRuntimeCheck", true))
            return Skipped("turned off by the setting Commands:AppRuntimeCheck.");

        // Khung Bosch (hai repo) cần chạy đồng thời hai máy chủ với cấu hình đăng nhập thật — không tự dựng được.
        if (sourceFolders.Count != 1)
            return Skipped("this project has separate backend and frontend repositories, which cannot be started automatically yet.");

        var launch = AppLaunchPlan.Find(Path.Combine(workspaceRoot, sourceFolders[0].Replace('/', Path.DirectorySeparatorChar)));
        if (launch == null)
            return Skipped("no runnable web app was found (a built .NET Web SDK project, or a package.json with a start script like `node <file>`).");
        if (!ToolAllowlists.ReadCommands(_configuration).Any(c => c.Equals(launch.Executable, StringComparison.OrdinalIgnoreCase)))
            return Skipped($"the command `{launch.Executable}` is not in Commands:Allowed.");
        if (DirectorySize(launch.Folder) > MaxCopyBytes)
            return Skipped("the app folder is too large to copy for a trial run.");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TotalTimeout);
        try
        {
            onProgress?.Invoke("build", "App check: starting the app and opening every page…", null);
            GeneratedAppPageReport? pages;
            await using (var app = await AppInstance.StartAsync(launch, deadline.Token))
            {
                if (!app.Ready)
                    return app.StartupVerdict();
                pages = await _browser.OpenAppAsync(app.BaseUrl, deadline.Token);
            }
            if (pages == null)
                return Skipped("the server has no Chromium browser to open the app.");

            var results = new ConcurrentDictionary<int, PocUatDriveResult>();
            if (scenarios.Count > 0)
                onProgress?.Invoke("build", $"App check: running {scenarios.Count} acceptance scenarios…", null);
            await Parallel.ForEachAsync(Enumerable.Range(0, scenarios.Count),
                new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = deadline.Token },
                async (index, token) =>
                {
                    await using var app = await AppInstance.StartAsync(launch, token);
                    if (!app.Ready)
                        return;
                    var result = await _browser.DriveAppScenarioAsync(app.BaseUrl, scenarios[index], index, token);
                    if (result != null)
                        results[index] = result;
                });

            return Compose(pages, results.OrderBy(r => r.Key).Select(r => r.Value).ToList(), scenarios.Count);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Skipped($"it took longer than {TotalTimeout.TotalMinutes:0} minutes.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Lỗi của chính cổng này không được biến thành lỗi của code vừa sinh.
            _logger.LogWarning(ex, "Generated app runtime check failed.");
            return Skipped($"the trial run failed ({TextClip.FirstLine(ex.Message)}).");
        }
    }

    internal static AppRuntimeResult Compose(GeneratedAppPageReport pages, IReadOnlyList<PocUatDriveResult> scenarios, int scenarioCount)
    {
        var failed = scenarios.Count(s => !s.Pass);
        var partial = scenarios.Count(s => s.Partial);
        var verdict = pages.Issues.Count > 0 || failed > 0 ? BuildVerdict.Fail : BuildVerdict.Pass;
        var summary = verdict == BuildVerdict.Pass
            ? $"The app runs: {pages.PagesOpened} pages opened, {scenarios.Count}/{scenarioCount} acceptance scenarios run, none broke{(partial > 0 ? $" ({partial} only partially checked)" : string.Empty)}."
            : $"The app runs but still breaks: {pages.Issues.Count} page errors, {failed}/{scenarioCount} acceptance scenarios broke.";

        var sb = Heading(verdict).AppendLine(summary);
        if (pages.Issues.Count > 0)
        {
            sb.AppendLine().AppendLine("### Lỗi khi mở trang");
            foreach (var issue in pages.Issues)
                sb.AppendLine($"- {issue}");
        }
        if (scenarios.Count > 0)
        {
            sb.AppendLine().AppendLine("### Kịch bản nghiệm thu (UAT)");
            foreach (var s in scenarios)
                sb.AppendLine($"- {(!s.Pass ? "GÃY" : s.Partial ? "ĐẠT MỘT PHẦN" : "ĐẠT")} — {s.Title}: {s.Detail}");
        }
        return new AppRuntimeResult(verdict, sb.ToString().TrimEnd(), summary);
    }

    private static AppRuntimeResult Skipped(string reason)
    {
        var summary = "The app was not tried: " + reason;
        return new AppRuntimeResult(BuildVerdict.Skipped, Heading(BuildVerdict.Skipped).Append(summary).ToString(), summary);
    }

    private static StringBuilder Heading(BuildVerdict verdict) =>
        new StringBuilder("## Kết quả chạy thử ứng dụng").AppendLine().AppendLine()
            .AppendLine(BuildVerdictParser.FormatRuntime(verdict)).AppendLine();

    private static long DirectorySize(string folder) =>
        new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);

    /// <summary>Một tiến trình của ứng dụng trên bản sao riêng, cổng riêng; dọn cả hai khi dispose.</summary>
    private sealed class AppInstance : IAsyncDisposable
    {
        // Ứng dụng tự thoát vì không nối được máy chủ ngoài (database, broker…): đó là môi trường, không phải code.
        private static readonly Regex MissingServer = new(
            @"SqlException|NpgsqlException|MySqlException|ECONNREFUSED|ENOTFOUND|network-related|connection refused|actively refused|No such host|Unable to connect",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly HttpClient Http = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(5) };

        private readonly string _folder;
        private readonly StringBuilder _log = new();
        private Process? _process;

        public string BaseUrl { get; }
        public bool Ready { get; private set; }

        private AppInstance(string folder, int port)
        {
            _folder = folder;
            BaseUrl = $"http://127.0.0.1:{port}";
        }

        public static async Task<AppInstance> StartAsync(AppLaunchPlan plan, CancellationToken cancellationToken)
        {
            var folder = Path.Combine(Path.GetTempPath(), $"icogen-app-{Guid.NewGuid():N}");
            var port = FreePort();
            var app = new AppInstance(folder, port);
            try
            {
                CopyWithoutData(plan.Folder, folder);
                var psi = new ProcessStartInfo
                {
                    FileName = plan.Executable, WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true
                };
                foreach (var argument in plan.Arguments)
                    psi.ArgumentList.Add(argument);
                if (plan.Executable == "dotnet")
                {
                    psi.ArgumentList.Add("--urls");
                    psi.ArgumentList.Add(app.BaseUrl);
                }
                // Biến môi trường của CHÍNH APP NÀY (connection string, bí mật SSO…, dạng "Section__Key") không được
                // rơi vào ứng dụng vừa sinh: nó sẽ đè cấu hình của ứng dụng đó và lộ bí mật cho code do model viết.
                foreach (var key in psi.Environment.Keys.Where(IsHostSetting).ToList())
                    psi.Environment.Remove(key);
                psi.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
                psi.Environment["PORT"] = port.ToString();
                psi.Environment["HOST"] = "127.0.0.1";

                app._process = Process.Start(psi) ?? throw new InvalidOperationException("the process could not be started.");
                app._process.OutputDataReceived += (_, e) => app.Log(e.Data);
                app._process.ErrorDataReceived += (_, e) => app.Log(e.Data);
                app._process.BeginOutputReadLine();
                app._process.BeginErrorReadLine();
                await app.WaitUntilReadyAsync(cancellationToken);
                return app;
            }
            catch
            {
                await app.DisposeAsync();
                throw;
            }
        }

        private async Task WaitUntilReadyAsync(CancellationToken cancellationToken)
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed < StartTimeout && !_process!.HasExited)
            {
                try
                {
                    using var response = await Http.GetAsync(BaseUrl, cancellationToken);
                    Ready = true;
                    return;
                }
                catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
                {
                    await Task.Delay(250, cancellationToken);
                }
            }
        }

        public AppRuntimeResult StartupVerdict()
        {
            string log;
            lock (_log) log = _log.ToString();
            if (_process is not { HasExited: true })
                return Skipped($"the app did not answer at {BaseUrl} within {StartTimeout.TotalSeconds:0} seconds.");
            if (MissingServer.IsMatch(log))
                return Skipped("the app needs an external server (a database, for example) that this machine does not have.");

            var summary = $"The app exits on startup (code {_process.ExitCode}).";
            var report = Heading(BuildVerdict.Fail).AppendLine(summary).AppendLine().AppendLine("```")
                .AppendLine(BuildOutputDigest.Extract(log)).Append("```").ToString();
            return new AppRuntimeResult(BuildVerdict.Fail, report, summary);
        }

        private void Log(string? line)
        {
            if (line == null)
                return;
            lock (_log)
                if (_log.Length < MaxLogChars)
                    _log.AppendLine(line);
        }

        public async ValueTask DisposeAsync()
        {
            if (_process != null)
            {
                try
                {
                    if (!_process.HasExited)
                        _process.Kill(entireProcessTree: true);
                    await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                }
                catch { /* đã thoát */ }
                _process.Dispose();
            }
            SafeFile.TryDeleteDirectory(_folder);
        }

        private static int FreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        private static void CopyWithoutData(string source, string target)
        {
            Directory.CreateDirectory(target);
            foreach (var file in Directory.EnumerateFiles(source))
                if (!Regex.IsMatch(Path.GetFileName(file), @"\.(db|sqlite3?)(-shm|-wal|-journal)?$", RegexOptions.IgnoreCase))
                    File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
            foreach (var directory in Directory.EnumerateDirectories(source))
                if (Path.GetFileName(directory) is not (".git" or "obj"))
                    CopyWithoutData(directory, Path.Combine(target, Path.GetFileName(directory)));
        }
    }

    internal static bool IsHostSetting(string key) =>
        key.Contains("__", StringComparison.Ordinal)
        || key.StartsWith("ASPNETCORE_", StringComparison.OrdinalIgnoreCase)
        || key.Equals("DOTNET_ENVIRONMENT", StringComparison.OrdinalIgnoreCase)
        || Regex.IsMatch(key, "SECRET|TOKEN|PASSWORD|API_?KEY", RegexOptions.IgnoreCase);
}
