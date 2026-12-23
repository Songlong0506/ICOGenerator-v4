using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Poc;
using ICOGenerator.Services.Requirements;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ICOGenerator.Tests.Artifacts;

/// <summary>
/// Test chạy Chromium THẬT (headless) khi máy có browser — đường tìm: env POC_BROWSER_PATH hoặc
/// /opt/pw-browsers/chromium (môi trường CI/Claude web). Không có browser thì các test này chỉ xác
/// nhận hành vi fail-open (SKIPPED kèm lý do) — đúng hành vi production trên máy không cài Chromium.
/// </summary>
public class PocRuntimeCheckerTests : IAsyncLifetime
{
    private static readonly string? BrowserPath = FindBrowser();

    private readonly PlaywrightPocRuntimeChecker _checker;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "poc-runtime-tests", Guid.NewGuid().ToString("N"));

    public PocRuntimeCheckerTests()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Poc:RuntimeCheck:BrowserPath"] = BrowserPath
            })
            .Build();
        _checker = new PlaywrightPocRuntimeChecker(config, NullLogger<PlaywrightPocRuntimeChecker>.Instance);
        Directory.CreateDirectory(_dir);
    }

    private static string? FindBrowser()
    {
        var env = Environment.GetEnvironmentVariable("POC_BROWSER_PATH");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
            return env;
        const string claudeWebChromium = "/opt/pw-browsers/chromium";
        return File.Exists(claudeWebChromium) ? claudeWebChromium : null;
    }

    private async Task<PocRuntimeReport> CheckHtmlAsync(string html)
    {
        var path = Path.Combine(_dir, "poc-demo.html");
        await File.WriteAllTextAsync(path, html);
        return await _checker.CheckAsync(path);
    }

    private async Task<PocRuntimeReport> DriveAsync(string html, params UatScenario[] scenarios)
    {
        var path = Path.Combine(_dir, "poc-demo.html");
        await File.WriteAllTextAsync(path, html);
        return await _checker.CheckAsync(path, captureScreenshots: false, uatScenarios: scenarios);
    }

    private static UatScenario Scenario(string title, params string[] steps) =>
        new() { Title = title, Steps = steps.ToList() };

    private const string Shell = """
        <!doctype html><html><head><meta charset="utf-8"></head><body>
        <section class="page-view active" data-view="Trang chủ"><h1>Home</h1></section>
        <section class="page-view" data-view="Danh sách"><h1>List</h1></section>
        <script>
        window.pocNavigate = function (label) {
            document.querySelectorAll('section.page-view').forEach(function (s) {
                s.classList.toggle('active', (s.dataset.view || '').toLowerCase() === label.toLowerCase());
            });
        };
        </script>
        {SCRIPT}
        </body></html>
        """;

    [Fact]
    public async Task MissingFile_IsSkipped()
    {
        var report = await _checker.CheckAsync(Path.Combine(_dir, "khong-ton-tai.html"));

        Assert.False(report.Ran);
        Assert.NotNull(report.SkipReason);
    }

    [Fact]
    public async Task CleanPoc_PassingSelfTest_ReportsOk()
    {
        var report = await CheckHtmlAsync(Shell.Replace("{SCRIPT}", """
            <script>
            function pocSelfTest() {
                return [{ rule: 'BR-1', pass: 1 + 1 === 2, detail: 'cộng đúng' }];
            }
            </script>
            """));

        if (!report.Ran)
            return; // môi trường không có Chromium: fail-open là hành vi đúng, không còn gì để assert.

        Assert.Empty(report.Issues);
        Assert.Single(report.SelfTestResults);
        Assert.StartsWith("PASS", report.SelfTestResults[0]);
    }

    // Menu "chết": pocNavigate chạy tốt (lượt đi màn hình bằng JS pass sạch) nhưng CLICK vào mục menu
    // thì <main> không đổi — đúng lỗi của POC quản lý JD: script nghiệp vụ dựng lại sidebar sau khi đăng
    // nhập nên mục menu mất handler của shell, breadcrumb đổi mà nội dung vẫn nằm ở màn Đăng nhập.
    private const string SidebarShell = """
        <!doctype html><html><head><meta charset="utf-8"></head><body>
        <aside class="sidebar"><nav class="sidebar-nav">
          <div class="nav-item active"><span class="nav-label">Trang chủ</span></div>
          <div class="nav-item"><span class="nav-label">Danh sách</span></div>
        </nav></aside>
        <main class="page">
          <section class="page-view active" data-view="Trang chủ"><h1>Home</h1></section>
          <section class="page-view" data-view="Danh sách"><h1>List</h1></section>
        </main>
        <script>
        function showView(label) {
            document.querySelectorAll('section.page-view').forEach(function (s) {
                s.classList.toggle('active', (s.dataset.view || '').toLowerCase() === label.toLowerCase());
            });
        }
        window.pocNavigate = showView;
        {NAV_WIRING}
        </script>
        </body></html>
        """;

    // Lỗi cú pháp trong vùng POC_SCRIPT: báo cáo phải chỉ ĐÚNG dòng của vùng script kèm dòng code — không có
    // vị trí thì model đi săn bằng SearchInFiles/ReadFile/node, mỗi lượt gửi lại cả lịch sử.
    [Fact]
    public async Task ASyntaxErrorInThePocScript_IsReportedWithItsLineAndCode()
    {
        var report = await CheckHtmlAsync(Shell.Replace("{SCRIPT}",
            PocTemplate.ScriptStartMarker + "\n<script>\nfunction ok() { return 1; }\nvar total = sum(1,, 2);\n</script>\n" + PocTemplate.ScriptEndMarker));

        if (!report.Ran)
            return;

        var located = Assert.Single(report.Issues, i => i.StartsWith("Vị trí lỗi JS", StringComparison.Ordinal));
        Assert.Contains("dòng 2", located);
        Assert.Contains("var total = sum(1,, 2);", located);
        Assert.Equal(located, report.Issues[0]); // đứng đầu: mọi issue khác chỉ là hệ quả
    }

    [Fact]
    public void ErrorLocator_IgnoresLinesOutsideThePocScript()
    {
        var html = "<html>\n<script>var a = 1;</script>\n" + PocTemplate.ScriptStartMarker + "\n<script>\nvar b = ;\n</script>\n" + PocTemplate.ScriptEndMarker;

        Assert.Null(PocScriptErrorLocator.Describe(html, 2, 1, "SyntaxError"));   // script shell
        Assert.Contains("dòng 1", PocScriptErrorLocator.Describe(html, 5, 9, "SyntaxError")!);
        Assert.Null(PocScriptErrorLocator.Describe(html, 0, 0, "SyntaxError"));   // trình duyệt không báo dòng
    }

    [Fact]
    public async Task SidebarItem_ThatDoesNotSwitchView_BecomesIssue()
    {
        var report = await CheckHtmlAsync(SidebarShell.Replace("{NAV_WIRING}", ""));

        if (!report.Ran)
            return;

        Assert.Contains(report.Issues, i => i.Contains("CLICK mục menu") && i.Contains("Danh sách"));
    }

    [Fact]
    public async Task SidebarItem_WiredByDelegation_HasNoIssue()
    {
        var report = await CheckHtmlAsync(SidebarShell.Replace("{NAV_WIRING}", """
            document.addEventListener('click', function (e) {
                var item = e.target.closest('.sidebar-nav .nav-item');
                if (item) showView(item.querySelector('.nav-label').textContent.trim());
            });
            """));

        if (!report.Ran)
            return;

        Assert.DoesNotContain(report.Issues, i => i.Contains("CLICK mục menu"));
    }

    [Fact]
    public async Task FailingSelfTest_And_JsError_BecomeIssues()
    {
        var report = await CheckHtmlAsync(Shell.Replace("{SCRIPT}", """
            <script>
            undefinedFunctionCall();
            </script>
            <script>
            function pocSelfTest() {
                return [{ rule: 'BR-2', pass: false, detail: 'kỳ vọng 100, thực tế 90' }];
            }
            </script>
            """));

        if (!report.Ran)
            return;

        Assert.Contains(report.Issues, i => i.Contains("BR-2"));
        Assert.Contains(report.Issues, i => i.Contains("Lỗi JS"));
    }

    [Fact]
    public async Task PassingScenario_IsReportedAndNoIssue()
    {
        // window.pocScenarios(): kịch bản end-to-end (R-POC1) — pass thì vào ScenarioResults, không tạo issue.
        var report = await CheckHtmlAsync(Shell.Replace("{SCRIPT}", """
            <script>
            function pocScenarios() {
                return [{ title: 'Gửi rồi duyệt đơn', pass: true, detail: 'trạng thái cuối Đã duyệt' }];
            }
            </script>
            """));

        if (!report.Ran)
            return;

        Assert.Single(report.ScenarioResults);
        Assert.StartsWith("PASS", report.ScenarioResults[0]);
        Assert.DoesNotContain(report.Issues, i => i.Contains("Kịch bản nghiệp vụ"));
    }

    [Fact]
    public async Task FailingScenario_IsRecordedAsResultNotRuntimeIssue()
    {
        var report = await CheckHtmlAsync(Shell.Replace("{SCRIPT}", """
            <script>
            function pocScenarios() {
                return [{ title: 'Duyệt đơn xuyên màn', pass: false, detail: 'màn nhân viên vẫn hiện Chờ duyệt' }];
            }
            </script>
            """));

        if (!report.Ran)
            return;

        // Runtime chỉ ghi sự kiện; issue do PocUatCoverage sinh (gộp theo kịch bản để không đếm trùng).
        Assert.Contains(report.ScenarioResults, r => r.StartsWith("FAIL") && r.Contains("Duyệt đơn xuyên màn"));
        Assert.DoesNotContain(report.Issues, i => i.Contains("Kịch bản nghiệp vụ"));
    }

    [Fact]
    public async Task CaptureScreenshots_ReturnsDesktopAndMobileShotsPerOpenedScreen()
    {
        var path = Path.Combine(_dir, "poc-demo.html");
        await File.WriteAllTextAsync(path, Shell.Replace("{SCRIPT}", ""));

        var report = await _checker.CheckAsync(path, captureScreenshots: true);
        if (!report.Ran)
            return; // không có Chromium: fail-open, không có gì để assert.

        // Hai màn hình mở được (Trang chủ + Danh sách) ⇒ hai ảnh desktop…
        var desktop = report.Screenshots.Where(s => !s.Screen.Contains("điện thoại")).ToList();
        Assert.Equal(2, desktop.Count);
        Assert.Contains(desktop, s => s.Screen == "Trang chủ");

        // …cộng ảnh ở bề rộng ĐIỆN THOẠI cho Visual QA: lớp lỗi "vỡ trên màn hẹp" trước đây không cổng
        // nào thấy vì mọi thứ chỉ được kiểm ở 1440px.
        Assert.Contains(report.Screenshots, s => s.Screen.Contains("điện thoại"));

        Assert.All(report.Screenshots, s => Assert.True(s.Png.Length > 0));
    }

    [Fact]
    public async Task CaptureScreenshots_KeepsOnlyTheImagesVisualQaReads_InCaptureOrder()
    {
        // Mười màn > trần ảnh của Visual QA: chỉ ngần ấy ảnh ĐẦU được chụp thật (desktop trước), đúng những ảnh
        // PocVisualReviewer gửi cho model — ảnh điện thoại phía sau không còn bị mã hoá rồi vứt.
        var sections = string.Concat(Enumerable.Range(1, 10).Select(i =>
            $"<section class=\"page-view{(i == 1 ? " active" : "")}\" data-view=\"Man {i}\"><h1>Screen {i}</h1></section>"));
        var html = Shell
            .Replace("<section class=\"page-view active\" data-view=\"Trang chủ\"><h1>Home</h1></section>", sections)
            .Replace("<section class=\"page-view\" data-view=\"Danh sách\"><h1>List</h1></section>", "")
            .Replace("{SCRIPT}", "");
        var path = Path.Combine(_dir, "poc-demo.html");
        await File.WriteAllTextAsync(path, html);

        var report = await _checker.CheckAsync(path, captureScreenshots: true);
        if (!report.Ran)
            return;

        Assert.Equal(
            Enumerable.Range(1, PocVisualReviewer.MaxImages).Select(i => $"Man {i}"),
            report.Screenshots.Select(s => s.Screen));
        Assert.All(report.Screenshots, s => Assert.True(s.Png.Length > 0));
    }

    [Fact]
    public async Task WithoutCaptureFlag_NoScreenshots()
    {
        var report = await CheckHtmlAsync(Shell.Replace("{SCRIPT}", ""));
        if (!report.Ran)
            return;

        Assert.Empty(report.Screenshots);
    }

    [Fact]
    public async Task BlankSection_IsReported()
    {
        // Section mở được nhưng RỖNG TRƠN (không heading/nội dung) — heuristic màn-hình-trống (H).
        var html = """
            <!doctype html><html><head><meta charset="utf-8"></head><body>
            <section class="page-view active" data-view="Trống"></section>
            <script>
            window.pocNavigate = function (label) {
                document.querySelectorAll('section.page-view').forEach(function (s) {
                    s.classList.toggle('active', (s.dataset.view || '').toLowerCase() === label.toLowerCase());
                });
            };
            </script>
            </body></html>
            """;

        var report = await CheckHtmlAsync(html);
        if (!report.Ran)
            return;

        Assert.Contains(report.Issues, i => i.Contains("Trống") && i.Contains("TRỐNG"));
    }

    [Fact]
    public async Task BrokenNavigation_IsReported()
    {
        // pocNavigate ném lỗi → không màn hình nào mở được ngoài màn active sẵn.
        var html = """
            <!doctype html><html><head><meta charset="utf-8"></head><body>
            <section class="page-view" data-view="Báo cáo"></section>
            <script>window.pocNavigate = function () { throw new Error('hỏng'); };</script>
            </body></html>
            """;

        var report = await CheckHtmlAsync(html);
        if (!report.Ran)
            return;

        Assert.Contains(report.Issues, i => i.Contains("Báo cáo"));
    }

    // ---- Tự tải Chromium khi máy chưa có (ShouldAttemptInstall) ----
    // Quyết định "có tải không" được tách ra thuần tuý để test được mà không phải tải thật 150MB.

    private const string MissingBinaryError =
        "Executable doesn't exist at C:\\Users\\x\\AppData\\Local\\ms-playwright\\chromium_headless_shell-1228\\chrome-headless-shell.exe";

    [Fact]
    public void ShouldAttemptInstall_WhenBinaryMissing_AndNoExplicitPath()
    {
        Assert.True(PlaywrightPocRuntimeChecker.ShouldAttemptInstall(null, MissingBinaryError, autoInstallEnabled: true));
    }

    [Fact]
    public void ShouldAttemptInstall_IsFalse_WhenDisabledByConfig()
    {
        // Máy offline / CI có browser riêng: tắt cấu hình là không được tự ý tải gì về.
        Assert.False(PlaywrightPocRuntimeChecker.ShouldAttemptInstall(null, MissingBinaryError, autoInstallEnabled: false));
    }

    [Fact]
    public void ShouldAttemptInstall_IsFalse_WhenBrowserPathWasGiven()
    {
        // Đã chỉ đường dẫn browser mà vẫn fail ⇒ tải bộ Playwright về cũng không được dùng tới.
        Assert.False(PlaywrightPocRuntimeChecker.ShouldAttemptInstall(
            @"C:\Program Files\Edge\msedge.exe", MissingBinaryError, autoInstallEnabled: true));
    }

    [Fact]
    public void ShouldAttemptInstall_IsFalse_ForOtherLaunchFailures()
    {
        // Thiếu thư viện hệ điều hành: tải browser không chữa được, fail-open ngay thay vì tốn 150MB.
        Assert.False(PlaywrightPocRuntimeChecker.ShouldAttemptInstall(
            null, "Host system is missing dependencies to run browsers: libnss3.so", autoInstallEnabled: true));
    }

    [Fact]
    public async Task LaunchFailure_WithAutoInstallOff_StaysFailOpen()
    {
        // Đường dẫn browser trỏ vào file không tồn tại + tắt auto-install ⇒ SKIPPED kèm lý do, audit
        // tĩnh vẫn chạy. Đây là hành vi cũ và nó không được đổi.
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Poc:RuntimeCheck:BrowserPath"] = Path.Combine(_dir, "khong-co-browser.exe"),
                ["Poc:RuntimeCheck:AutoInstall"] = "false"
            })
            .Build();
        await using var checker = new PlaywrightPocRuntimeChecker(config, NullLogger<PlaywrightPocRuntimeChecker>.Instance);

        var path = Path.Combine(_dir, "poc-demo.html");
        await File.WriteAllTextAsync(path, Shell.Replace("{SCRIPT}", ""));
        var report = await checker.CheckAsync(path);

        Assert.False(report.Ran);
        Assert.NotNull(report.SkipReason);
        Assert.Contains("Chromium", report.SkipReason);
    }

    // ===== VIEW AS trên SHELL THẬT =====
    // Các test dưới đây dựng POC từ chính vỏ POC thật (Prompts/Design/poc-shell/) rồi mở bằng Chromium: đây là
    // tầng duy nhất chứng minh cơ chế đổi vai của shell CHẠY THẬT (lọc menu, mở màn của vai, không ném
    // lỗi JS). Trước đây vai do script của agent tự dựng sau một màn đăng nhập giả nên không cổng nào
    // kiểm được nó.
    private static string RealShellPoc(string[] roles, List<PocNavItem> nav, string content)
    {
        var template = PocShellSource.Compose();
        var html = PocTemplate.SeedFromTemplate(template)!;
        html = PocTemplate.ReplaceNav(html, nav);
        html = PocTemplate.ReplaceRoles(html, roles);
        return PocTemplate.ReplaceContent(html, content)!;
    }

    // Gallery của design system = vỏ thật + mọi thành phần: chạy trong Chromium không được có lỗi JS, và mọi
    // trang (màn mẫu + nền tảng + thành phần) phải mở được qua menu dựng từ chính các section.
    [Fact]
    public async Task RealShell_DesignSystemGallery_OpensEveryPageWithoutJsErrors()
    {
        var report = await CheckHtmlAsync(PocShell.ComposeGallery(PocShellSource.Directory()));
        if (!report.Ran)
            return;

        Assert.DoesNotContain(report.Issues, i =>
            i.Contains(PocJsErrors.UncaughtTag) || i.Contains(PocJsErrors.ConsoleErrorTag) || i.Contains("không mở được"));
    }

    // Bản demo dựng từ ĐẶC TẢ MÀN HÌNH chạy trên vỏ thật: mọi màn mở được không lỗi JS, script nghiệp vụ đọc được dữ
    // liệu mẫu bằng pocData() và nhận cú bấm của một hành động thiết kế bằng pocAction() — kể cả nút trên dòng bảng.
    [Fact]
    public async Task RealShell_ScreenSpecDemo_RunsAndHandsDataAndActionsToTheScript()
    {
        var model = new ICOGenerator.Services.Poc.Spec.PocSpecModel(ICOGenerator.Tests.Poc.PocScreenSpecTests.Blueprint());
        var spec = ICOGenerator.Services.Poc.Spec.PocSpecStore.Parse(ICOGenerator.Tests.Poc.PocScreenSpecTests.Data, out _)!;
        var rendering = ICOGenerator.Services.Poc.Spec.PocSpecRenderer.Render(model, spec);
        var html = RealShellPoc(rendering.Roles.ToArray(), rendering.NavItems.ToList(), rendering.Content);
        html = PocTemplate.ReplaceScript(html, """
            var requests = pocData('leaveRequest');
            var clicked = null;
            pocAction('T-2', function (a) { clicked = a.id + ':' + a.from + '>' + a.to; });
            function pocSelfTest() {
                pocNavigate('My Requests');
                document.querySelector('section[data-view="My Requests"] tr[data-id="LR-0001"] [data-poc-action="T-2"]').click();
                return [{ rule: 'BR-1', pass: requests.length === 5 && requests[0].title === 'Nghỉ phép Tết' && clicked === 'LR-0001:Draft>Submitted',
                          detail: requests.length + ' records, clicked ' + clicked }];
            }
            """)!;

        var report = await CheckHtmlAsync(html);
        if (!report.Ran)
            return;

        Assert.DoesNotContain(report.Issues, i =>
            i.Contains(PocJsErrors.UncaughtTag) || i.Contains(PocJsErrors.ConsoleErrorTag) || i.Contains("không mở được"));
        Assert.StartsWith("PASS", Assert.Single(report.SelfTestResults));
    }

    // Runtime của shell làm bản demo dựng từ đặc tả chạy được mà KHÔNG cần script nghiệp vụ: lưu form thêm một bản ghi
    // (mã theo mẫu mã đang có, trạng thái đầu) và dòng mới hiện ở bảng kèm nút đúng trạng thái; bấm Submit trên dòng đó
    // chuyển trạng thái, KPI tính lại; ô tìm kiếm lọc dòng.
    [Fact]
    public async Task RealShell_ScreenSpecRuntime_FormTransitionKpiAndSearchWorkWithoutAScript()
    {
        var model = new ICOGenerator.Services.Poc.Spec.PocSpecModel(ICOGenerator.Tests.Poc.PocScreenSpecTests.Blueprint());
        var spec = ICOGenerator.Services.Poc.Spec.PocSpecStore.Parse(ICOGenerator.Tests.Poc.PocScreenSpecTests.Data, out _)!;
        var rendering = ICOGenerator.Services.Poc.Spec.PocSpecRenderer.Render(model, spec);
        var html = RealShellPoc(rendering.Roles.ToArray(), rendering.NavItems.ToList(), rendering.Content);
        html = PocTemplate.ReplaceScript(html, """
            function pocSelfTest() {
                var out = [];
                function check(rule, pass, detail) { out.push({ rule: rule, pass: !!pass, detail: detail }); }
                var form = document.querySelector('form[data-poc-form="leaveRequest"]');
                form.querySelector('[name="title"]').value = 'Nghỉ bù';
                var type = form.querySelector('[name="leaveType"]');
                if (!Array.prototype.some.call(type.options, function (o) { return o.value === 'Annual'; })) {
                    var o = document.createElement('option'); o.value = o.textContent = 'Annual'; type.appendChild(o);
                }
                type.value = 'Annual';
                form.querySelector('[name="days"]').value = '2';
                form.querySelector('[name="startDate"]').value = '2027-02-01';
                form.requestSubmit();
                var rec = pocStore.get('leaveRequest', 'LR-0006');
                check('BR-1', rec && rec.status === 'Draft' && rec.days === 2, JSON.stringify(rec));
                var row = document.querySelector('section[data-view="My Requests"] tr[data-id="LR-0006"]');
                var submit = row && row.querySelector('[data-poc-action="T-2"]');
                check('BR-2', row && row.getAttribute('data-state') === 'Draft' && submit && !submit.hidden, row ? row.outerHTML.slice(0, 300) : 'no row');
                submit.click();
                row = document.querySelector('section[data-view="My Requests"] tr[data-id="LR-0006"]');
                submit = row.querySelector('[data-poc-action="T-2"]');
                check('BR-3', pocStore.get('leaveRequest', 'LR-0006').status === 'Submitted' && row.getAttribute('data-state') === 'Submitted' && submit.hidden,
                    'status ' + pocStore.get('leaveRequest', 'LR-0006').status);
                var kpi = document.querySelector('section[data-view="Overview"] [data-poc-metric]');
                check('DASH-1', kpi.textContent.trim() === '3', 'pending ' + kpi.textContent);
                var box = document.querySelector('section[data-view="My Requests"] [data-poc-search]');
                box.value = 'Khám';
                box.dispatchEvent(new Event('input', { bubbles: true }));
                var shown = document.querySelectorAll('section[data-view="My Requests"] tr[data-id]:not([hidden])').length;
                check('BR-4', shown === 1, shown + ' rows shown');
                return out;
            }
            """)!;

        var report = await CheckHtmlAsync(html);
        if (!report.Ran)
            return;

        Assert.DoesNotContain(report.Issues, i =>
            i.Contains(PocJsErrors.UncaughtTag) || i.Contains(PocJsErrors.ConsoleErrorTag) || i.Contains("không mở được"));
        Assert.All(report.SelfTestResults, r => Assert.StartsWith("PASS", r));
        Assert.Equal(5, report.SelfTestResults.Count);
    }

    // Component tự viết làm nội dung chính của màn: khung `fit` cao theo phần đã vẽ (không cuộn trong khung), và nút
    // vẽ trong widget chạy hành động trên dòng của màn qua api.action — đúng nút của thanh chọn, nên trạng thái đổi
    // trong pocStore như khi bấm trên bảng. Gọi một hành động không có trên màn là lỗi của widget, checker phải thấy
    // nó dù khung báo "đã vẽ" ngay sau đó.
    [Fact]
    public async Task RealShell_Widget_FitGrowsWithItsDrawing_AndApiActionRunsTheRowAction()
    {
        var model = new ICOGenerator.Services.Poc.Spec.PocSpecModel(ICOGenerator.Tests.Poc.PocWidgetBlockTests.Blueprint());
        var grid = System.Text.Json.JsonSerializer.Serialize(
            "var seats = api.records('Seat');" +
            "seats.forEach(function (s) { api.el('div', { 'class': 'seat', style: { height: '90px' }, text: s.seatNo + ' ' + s.status }, root); });" +
            "if (!api.state.done) { api.state.done = true; var a = api.actions(seats[0].id); api.action(a.length ? a[0].task : 'none', seats[0].id); }");
        var wrong = System.Text.Json.JsonSerializer.Serialize(
            "api.el('div', { text: 'x' }, root); if (!api.state.done) { api.state.done = true; api.action('Teleport', api.records('Seat')[0].id); }");
        var spec = ICOGenerator.Services.Poc.Spec.PocSpecStore.Parse(
            "{ \"schemaVersion\": 1, \"appName\": \"Venue\", \"data\": " + ICOGenerator.Tests.Poc.PocWidgetBlockTests.Data + ", \"screens\": [ { \"screen\": \"Seating\", \"blocks\": [ " +
            "{ \"type\": \"widget\", \"id\": \"grid\", \"object\": \"Seat\", \"fit\": true, \"reason\": \"Seats are picked as cards.\", \"script\": " + grid + " }, " +
            "{ \"type\": \"widget\", \"id\": \"bad\", \"object\": \"Seat\", \"reason\": \"Wrong wiring on purpose.\", \"script\": " + wrong + " } ] } ] }", out var error)
            ?? throw new InvalidOperationException(error);
        var rendering = ICOGenerator.Services.Poc.Spec.PocSpecRenderer.Render(model, spec);
        var html = RealShellPoc(rendering.Roles.ToArray(), rendering.NavItems.ToList(), rendering.Content);
        html = PocTemplate.ReplaceScript(html, """
            function pocSelfTest() {
                var a1 = pocStore.records('seat').filter(function (r) { return r.seatNo === 'A1'; })[0];
                // Đọc chiều cao khung đã đặt, không đo: lúc self-test chạy checker đã đi qua màn khác — màn ẩn thì
                // khung không có bố cục, và nó không được co về tối thiểu vì thế (lỗi đã gặp ở chính test này).
                var host = document.querySelector('.poc-widget.is-fit');
                var h = parseInt(host.style.getPropertyValue('--widget-h'), 10);
                return [
                    { rule: 'BR-1', pass: a1.status === 'Held', detail: 'A1 is ' + a1.status },
                    { rule: 'BR-2', pass: h >= 270, detail: 'fit frame is ' + h + 'px for three 90px rows' }
                ];
            }
            """)!;

        var report = await CheckHtmlAsync(html);
        if (!report.Ran)
            return;

        Assert.All(report.SelfTestResults, r => Assert.StartsWith("PASS", r));
        Assert.Equal(2, report.SelfTestResults.Count);
        Assert.Contains(report.Issues, i => i.Contains("#seating-bad") && i.Contains("not a row action"));
        Assert.DoesNotContain(report.Issues, i => i.Contains("#seating-grid"));
    }

    // Lưới thẻ của shell (khối gallery) chạy thật không cần script: nút hành động trên thẻ chuyển trạng thái và thẻ
    // vẽ lại (badge, nút theo trạng thái), ô tìm lọc thẻ, bản ghi mới hiện thành thẻ mới với nút của trạng thái đầu.
    [Fact]
    public async Task RealShell_Gallery_CardActionsSearchAndNewRecordsFollowTheStore()
    {
        var model = new ICOGenerator.Services.Poc.Spec.PocSpecModel(ICOGenerator.Tests.Poc.PocWidgetBlockTests.Blueprint());
        var spec = ICOGenerator.Services.Poc.Spec.PocSpecStore.Parse(
            "{ \"schemaVersion\": 1, \"appName\": \"Venue\", \"data\": " + ICOGenerator.Tests.Poc.PocWidgetBlockTests.Data +
            ", \"screens\": [ { \"screen\": \"Seating\", \"blocks\": [ { \"type\": \"gallery\", \"id\": \"seats\", \"object\": \"Seat\" } ] } ] }", out var error)
            ?? throw new InvalidOperationException(error);
        var rendering = ICOGenerator.Services.Poc.Spec.PocSpecRenderer.Render(model, spec);
        var html = RealShellPoc(rendering.Roles.ToArray(), rendering.NavItems.ToList(), rendering.Content);
        html = PocTemplate.ReplaceScript(html, """
            function pocSelfTest() {
                var out = [];
                function check(rule, pass, detail) { out.push({ rule: rule, pass: !!pass, detail: detail }); }
                function card(id) { return document.querySelector('.gallery .gal-card[data-id="' + id + '"]'); }
                var hold = card('A1').querySelector('[data-poc-action="T-1"]');
                var shown = hold && !hold.hidden;
                hold.click();
                var a1 = card('A1');
                check('BR-1', shown && pocStore.get('seat', 'A1').status === 'Held' && a1.getAttribute('data-state') === 'Held'
                    && a1.querySelector('[data-poc-action="T-1"]').hidden && a1.querySelector('.gal-status').textContent.trim() === 'Held',
                    'A1 ' + pocStore.get('seat', 'A1').status + ' / card ' + a1.getAttribute('data-state'));
                var box = document.querySelector('.gallery [data-gal-search]');
                box.value = 'B1';
                box.dispatchEvent(new Event('input', { bubbles: true }));
                var visible = document.querySelectorAll('.gallery .gal-card:not([hidden])').length;
                check('BR-2', visible === 1 && !card('B1').hidden, visible + ' cards shown for B1');
                box.value = '';
                box.dispatchEvent(new Event('input', { bubbles: true }));
                pocStore.add('seat', { seatNo: 'C9', row: 2, col: 2, status: 'Free' });
                var fresh = Array.prototype.filter.call(document.querySelectorAll('.gallery .gal-card'), function (c) { return c.textContent.indexOf('C9') >= 0; })[0];
                check('BR-3', fresh && !fresh.querySelector('[data-poc-action="T-1"]').hidden, fresh ? fresh.outerHTML.slice(0, 200) : 'no card for C9');
                return out;
            }
            """)!;

        var report = await CheckHtmlAsync(html);
        if (!report.Ran)
            return;

        Assert.DoesNotContain(report.Issues, i => i.Contains(PocJsErrors.UncaughtTag) || i.Contains(PocJsErrors.ConsoleErrorTag));
        Assert.All(report.SelfTestResults, r => Assert.StartsWith("PASS", r));
        Assert.Equal(3, report.SelfTestResults.Count);
    }

    // Hiện trường + dashboard chạy thật trên vỏ (E2E "MES Pushbelt"): nút của QC ẩn với Operator và hiện với QC (luật
    // CSS của roles.js, cả trên dòng runtime vẽ lại); line chuyển sang Stopped thì thẻ trạm và ô TV đổi sang màu đỏ,
    // nút "Resume Line" hiện; ô chọn line đổi thẻ; Pareto/waterfall vẽ SVG; ô bảng và KPI có mục tiêu đổi màu theo số mới.
    [Fact]
    public async Task RealShell_Shopfloor_StationDisplayRolesAndDashboardFollowTheStore()
    {
        var model = new ICOGenerator.Services.Poc.Spec.PocSpecModel(ICOGenerator.Tests.Poc.PocShopfloorTests.Blueprint());
        var spec = ICOGenerator.Services.Poc.Spec.PocSpecStore.Parse(
            "{ \"schemaVersion\": 1, \"appName\": \"MES\", \"data\": " + ICOGenerator.Tests.Poc.PocShopfloorTests.Data + """
            , "screens": [ { "screen": "Production Dashboard", "blocks": [
              { "type": "kpis", "id": "k", "items": [ { "label": "Stopped lines", "object": "Line", "where": { "Status": "Stopped" }, "target": 1, "better": "lower" } ] },
              { "type": "chart", "id": "pareto", "object": "Hourly Output", "chart": "pareto", "groupBy": "Hour", "aggregate": "sum", "field": "OK Quantity" },
              { "type": "chart", "id": "loss", "object": "Hourly Output", "chart": "waterfall", "groupBy": "Hour", "aggregate": "sum", "field": "OK Quantity",
                "items": [ { "label": "Planned", "object": "Hourly Output", "aggregate": "sum", "field": "Achievement" } ] },
              { "type": "table", "id": "hours", "object": "Hourly Output", "task": "T-9", "columns": ["Hour", "Achievement"],
                "highlights": [ { "field": "Achievement", "below": 90, "tone": "bad" }, { "field": "Achievement", "above": 100, "tone": "good" } ] } ] } ] }
            """, out var error) ?? throw new InvalidOperationException(error);
        var rendering = ICOGenerator.Services.Poc.Spec.PocSpecRenderer.Render(model, spec);
        var html = RealShellPoc(rendering.Roles.ToArray(), rendering.NavItems.ToList(), rendering.Content);
        html = PocTemplate.ReplaceScript(html, """
            function pocSelfTest() {
                var out = [];
                function check(rule, pass, detail) { out.push({ rule: rule, pass: !!pass, detail: detail }); }
                function shown(el) { return !!el && getComputedStyle(el).display !== 'none'; }
                var kpi = document.querySelector('.kpi.has-target'), wasGood = kpi.classList.contains('is-good');   // 1 stopped line, target ≤ 1
                var approve = document.querySelector('section[data-view="First Sample List"] [data-poc-action="T-5"]');
                pocSetRole('Operator');
                var asOperator = shown(approve);
                pocSetRole('QC');
                check('BR-1', !asOperator && shown(approve), 'operator sees approve: ' + asOperator);

                pocSetRole('Shift Leader');
                pocStore.transition('line', 'RING-01', 'Stopped');
                var card = document.querySelector('.station .station-card[data-id="RING-01"]');
                var resume = card.querySelector('[data-poc-action="T-2"]'), stop = card.querySelector('[data-poc-action="T-1"]');
                check('BR-2', card.classList.contains('tone-danger') && !resume.hidden && stop.hidden
                    && card.querySelector('[data-station-state]').textContent === 'Stopped', card.className);
                var tile = document.querySelector('.tv-board .tv-tile[data-id="RING-01"]');
                check('BR-3', tile.classList.contains('tone-danger') && tile.getAttribute('data-state') === 'Stopped', tile.className);

                var pick = document.querySelector('.station [data-station-pick]');
                pick.value = 'ASSY-01';
                pick.dispatchEvent(new Event('change', { bubbles: true }));
                check('BR-4', !document.querySelector('.station-card[data-id="ASSY-01"]').hidden && card.hidden, 'picked ' + pick.value);

                pocNavigate('Production Dashboard');
                var pareto = document.querySelector('[data-poc-block="production-dashboard-pareto"] [data-chart], #production-dashboard-pareto');
                var host = document.getElementById('production-dashboard-pareto');
                window.pocChart(host, JSON.parse(host.getAttribute('data-chart')));
                check('BR-5', host.querySelector('svg .pareto-ref') && host.querySelectorAll('svg circle').length === 3, host.innerHTML.slice(0, 200));
                var loss = document.getElementById('production-dashboard-loss');
                window.pocChart(loss, JSON.parse(loss.getAttribute('data-chart')));
                check('BR-6', loss.querySelectorAll('svg rect.mark').length === 5, loss.querySelectorAll('svg rect.mark').length + ' bars');

                var row = document.querySelector('section[data-view="Production Dashboard"] table tbody tr[data-id]');
                var before = row.cells[1].className;
                pocStore.update('hourlyOutput', row.getAttribute('data-id'), { achievement: 120 });
                row = document.querySelector('section[data-view="Production Dashboard"] table tbody tr[data-id="' + row.getAttribute('data-id') + '"]');
                check('BR-7', before.indexOf('cell-tone-bad') >= 0 && row.cells[1].classList.contains('cell-tone-good'), before + ' -> ' + row.cells[1].className);

                pocStore.transition('line', 'ASSY-01', 'Stopped');
                check('BR-8', wasGood && kpi.classList.contains('is-bad') && kpi.querySelector('.kpi-value').textContent.trim() === '3', kpi.className);
                return out;
            }
            """)!;

        var report = await CheckHtmlAsync(html);
        if (!report.Ran)
            return;

        Assert.DoesNotContain(report.Issues, i => i.Contains(PocJsErrors.UncaughtTag) || i.Contains(PocJsErrors.ConsoleErrorTag));
        Assert.All(report.SelfTestResults, r => Assert.StartsWith("PASS", r));
        Assert.Equal(8, report.SelfTestResults.Count);
    }

    // Bộ mạng xã hội (kit-social.js) chạy thật trên vỏ: Thích + bảng sáu cảm xúc, bình luận thành bản ghi dưới bài,
    // Chia sẻ đẩy bài mới lên đầu feed, giờ tương đối, gửi tin vào hội thoại đang mở, chuyển hội thoại, chuyển hồ sơ.
    // Ca gốc: E2E "Bosch Connect" — News Feed ra một bảng, không bấm Thích hay viết bình luận được.
    [Fact]
    public async Task RealShell_Social_FeedChatProfile_RunLikeASocialNetwork()
    {
        var (blueprint, data) = ICOGenerator.Tests.Poc.PocSocialBlockTests.WithNotifications();
        var model = new ICOGenerator.Services.Poc.Spec.PocSpecModel(blueprint);
        var spec = ICOGenerator.Services.Poc.Spec.PocSpecStore.Parse(
            "{ \"schemaVersion\": 1, \"appName\": \"Bosch Connect\", \"data\": " + data + ", \"screens\": [] }", out var error)
            ?? throw new InvalidOperationException(error);
        var rendering = ICOGenerator.Services.Poc.Spec.PocSpecRenderer.Render(model, spec);
        var html = RealShellPoc(rendering.Roles.ToArray(), rendering.NavItems.ToList(), rendering.Content);
        html = PocTemplate.ReplaceScript(html, """
            function pocSelfTest() {
                var out = [];
                function check(rule, pass, detail) { out.push({ rule: rule, pass: !!pass, detail: detail }); }
                function card(id) { return document.querySelector('.feed .feed-card[data-id="' + id + '"]'); }
                var p1 = card('P-001');
                p1.querySelector('[data-feed-act="like"]').click();
                var reacts = p1.querySelector('[data-feed-reacts]').textContent;
                check('BR-1', p1.getAttribute('data-my-reaction') === 'Like' && reacts.indexOf('You') >= 0, 'reaction ' + p1.getAttribute('data-my-reaction') + ' / ' + reacts);
                p1.querySelector('[data-feed-react="Love"]').click();
                check('BR-2', p1.getAttribute('data-my-reaction') === 'Love' && p1.querySelector('.feed-act-word').textContent === 'Love', 'reaction ' + p1.getAttribute('data-my-reaction'));
                var form = p1.querySelector('[data-feed-comment-form]');
                form.querySelector('input').value = 'Great job team';
                form.requestSubmit();
                var added = pocStore.records('comment').filter(function (c) { return c.content === 'Great job team'; })[0];
                check('BR-3', added && added.post === 'P-001' && p1.textContent.indexOf('Great job team') >= 0
                    && p1.querySelector('[data-feed-show-comments]').textContent === '5 comments', added ? JSON.stringify(added) : 'no comment record');
                p1.querySelector('[data-feed-act="share"]').click();
                var top = document.querySelector('.feed .feed-list > .feed-card');
                check('BR-4', top && top !== p1 && top.querySelector('.feed-shared') && top.querySelector('.feed-shared').textContent.indexOf('500 days') >= 0,
                    top ? top.outerHTML.slice(0, 160) : 'no new card');
                var t = document.querySelector('.feed-card[data-id="P-002"] time.feed-time');
                check('BR-5', t && t.textContent !== '2026-12-18 07:00' && t.title === '2026-12-18 07:00', t ? t.textContent + ' / ' + t.title : 'no time');
                var chat = document.querySelector('.chat');
                var input = chat.querySelector('[data-chat-form] input');
                input.value = 'See you at 9';
                chat.querySelector('[data-chat-form]').requestSubmit();
                var bubbles = chat.querySelectorAll('.chat-thread[data-thread="CV-1"] .chat-msg');
                var last = bubbles[bubbles.length - 1];
                check('BR-6', last && last.classList.contains('is-me') && last.textContent.indexOf('See you at 9') >= 0
                    && chat.querySelector('.chat-item[data-thread="CV-1"] .chat-last').textContent === 'You: See you at 9', last ? last.outerHTML.slice(0, 160) : 'no bubble');
                chat.querySelector('.chat-item[data-thread="CV-2"]').click();
                check('BR-7', !chat.querySelector('.chat-thread[data-thread="CV-2"]').hidden && chat.querySelector('.chat-thread[data-thread="CV-1"]').hidden
                    && !chat.querySelector('.chat-item[data-thread="CV-2"]').classList.contains('is-unread'), 'thread switch');
                var prof = document.querySelector('.prof');
                var people = prof.querySelectorAll('.prof-person');
                people[1].click();
                var shown = prof.querySelector('.prof-page:not([hidden]) .prof-name');
                check('BR-8', shown && shown.textContent === 'Vu Thi Lan', shown ? shown.textContent : 'no page');
                var box = document.querySelector('.notif');
                var first = box.querySelector('.notif-item.is-unread');
                first.click();
                var rec = pocStore.get('notification', first.getAttribute('data-id'));
                check('BR-9', !first.classList.contains('is-unread') && rec && rec.isRead === true && box.querySelector('.notif-count').textContent === '1',
                    'count ' + box.querySelector('.notif-count').textContent);
                box.querySelector('[data-notif-filter="unread"]').click();
                var shownRows = box.querySelectorAll('.notif-item:not([hidden])').length;
                box.querySelector('[data-notif-all-read]').click();
                check('BR-10', shownRows === 1 && box.querySelectorAll('.notif-item.is-unread').length === 0 && box.querySelector('.notif-count').textContent === '0',
                    shownRows + ' unread rows shown');
                return out;
            }
            """)!;

        var report = await CheckHtmlAsync(html);
        if (!report.Ran)
            return;

        Assert.DoesNotContain(report.Issues, i => i.Contains(PocJsErrors.UncaughtTag) || i.Contains(PocJsErrors.ConsoleErrorTag));
        Assert.All(report.SelfTestResults, r => Assert.StartsWith("PASS", r));
        Assert.Equal(10, report.SelfTestResults.Count);
    }

    // Lưới thẻ dạng trang bán hàng: bấm thẻ mở trang sản phẩm (#pocItem) chở nút của thẻ + nút detail-header theo
    // trạng thái; nút ở đó chạy như trên thẻ (đóng trang sản phẩm trước). Thẻ đổi sang trạng thái khác "đang bán" thì
    // rời lưới và menu "…" của nó ẩn; công tắc "Show all statuses" hiện lại; giá 0 là "Free".
    [Fact]
    public async Task RealShell_Gallery_ItemPage_StatusFilter_AndMoreMenuFollowTheState()
    {
        var model = new ICOGenerator.Services.Poc.Spec.PocSpecModel(ICOGenerator.Tests.Poc.PocGalleryBlockTests.Blueprint());
        var rendering = ICOGenerator.Services.Poc.Spec.PocSpecRenderer.Render(model, ICOGenerator.Tests.Poc.PocGalleryBlockTests.Spec());
        var html = RealShellPoc(rendering.Roles.ToArray(), rendering.NavItems.ToList(), rendering.Content);
        html = PocTemplate.ReplaceScript(html, """
            function pocSelfTest() {
                var out = [];
                function check(rule, pass, detail) { out.push({ rule: rule, pass: !!pass, detail: detail }); }
                function card(id) { return document.querySelector('.gallery .gal-card[data-id="' + id + '"]'); }
                card('L-1').querySelector('.gal-title').click();
                var item = document.getElementById('pocItem');
                var labels = item ? Array.prototype.filter.call(item.querySelectorAll('.gal-item-actions [data-poc-action]'), function (b) { return !b.hidden; })
                    .map(function (b) { return b.textContent.trim(); }) : [];
                check('GAL-1', item && labels.indexOf('Buy Item') >= 0 && labels.indexOf('Report Violation') >= 0 && labels.indexOf('Extend Listing') >= 0
                    && item.textContent.indexOf('Seller Bob') >= 0 && item.textContent.indexOf('Barely used.') >= 0, labels.join(' | '));
                pocStore.update('listing', 'L-1', { status: 'Sold' });
                var sold = card('L-1');
                check('GAL-2', sold.hidden && sold.querySelector('.gal-more').hidden, 'hidden ' + sold.hidden + ' / menu hidden ' + sold.querySelector('.gal-more').hidden);
                var all = document.querySelector('.gallery [data-gal-all]');
                all.checked = true;
                all.dispatchEvent(new Event('change', { bubbles: true }));
                check('GAL-3', !card('L-1').hidden && !card('L-3').hidden && document.querySelector('.gallery .gal-count').textContent === '3 Listings',
                    document.querySelector('.gallery .gal-count').textContent);
                check('GAL-4', card('L-2').querySelector('.gal-price').textContent === 'Free', card('L-2').querySelector('.gal-price').textContent);
                return out;
            }
            """)!;

        var report = await CheckHtmlAsync(html);
        if (!report.Ran)
            return;

        Assert.DoesNotContain(report.Issues, i => i.Contains(PocJsErrors.UncaughtTag) || i.Contains(PocJsErrors.ConsoleErrorTag));
        Assert.All(report.SelfTestResults, r => Assert.StartsWith("PASS", r));
        Assert.Equal(4, report.SelfTestResults.Count);
    }

    // Đợt 5: bảng dữ liệu chuẩn production của shell (table.js) và trạng thái màn (view-states.js) chạy trên
    // bản dựng từ đặc tả — sắp xếp, phân trang, lọc + chip + xoá lọc, và bộ chọn trạng thái — không cần script riêng.
    [Fact]
    public async Task RealShell_ScreenSpecTable_SortPageFilterAndViewStateWorkWithoutAScript()
    {
        var rows = string.Join(",", Enumerable.Range(1, 7).Select(i =>
            $"{{ \"Request ID\": \"LR-{i:0000}\", \"Title\": \"R{i}\", \"Leave Type\": \"Annual\", \"Days\": {i}, \"Start Date\": \"2026-10-0{i}\", \"Status\": \"{(i <= 3 ? "Draft" : "Submitted")}\" }}"));
        var json = ICOGenerator.Tests.Poc.PocScreenSpecTests.TableSpec(5,
            "{ \"Leave Type\": [ { \"Name\": \"Annual\", \"Status\": \"Active\" } ], \"Leave Request\": [" + rows + "] }");
        var model = new ICOGenerator.Services.Poc.Spec.PocSpecModel(ICOGenerator.Tests.Poc.PocScreenSpecTests.Blueprint());
        var spec = ICOGenerator.Services.Poc.Spec.PocSpecStore.Parse(json, out var error)!;
        Assert.True(spec != null, error);
        var rendering = ICOGenerator.Services.Poc.Spec.PocSpecRenderer.Render(model, spec);
        var html = RealShellPoc(rendering.Roles.ToArray(), rendering.NavItems.ToList(), rendering.Content);
        html = PocTemplate.ReplaceScript(html, """
            function pocSelfTest() {
                var out = [];
                function check(rule, pass, detail) { out.push({ rule: rule, pass: !!pass, detail: detail }); }
                var table = document.getElementById('my-requests-reqs');
                var count = document.querySelector('.table-foot[data-pager-for="#my-requests-reqs"] .table-count');
                function shown() { return Array.prototype.filter.call(table.querySelectorAll('tbody tr[data-id]'), function (r) { return !r.hidden; }); }
                check('TBL-1', shown().length === 5 && count.textContent === 'Showing 1–5 of 7 leave requests', shown().length + ' / ' + count.textContent);
                var sort = table.querySelector('th[data-field="title"] [data-sort]');
                sort.click();
                sort.click();
                check('TBL-2', sort.closest('th').getAttribute('aria-sort') === 'descending' && shown()[0].getAttribute('data-id') === 'LR-0007',
                    sort.closest('th').getAttribute('aria-sort') + ' ' + shown()[0].getAttribute('data-id'));
                document.querySelector('.table-foot[data-pager-for="#my-requests-reqs"] [data-page="2"]').click();
                check('TBL-3', shown().length === 2 && count.textContent === 'Showing 6–7 of 7 leave requests', shown().length + ' / ' + count.textContent);
                var filter = document.querySelector('[data-poc-filter="#my-requests-reqs"][data-field="status"]');
                filter.value = 'Draft';
                filter.dispatchEvent(new Event('change', { bubbles: true }));
                var chips = document.querySelector('.filter-chips[data-chips-for="#my-requests-reqs"]');
                var clear = document.querySelector('[data-poc-clear="#my-requests-reqs"]');
                check('TBL-4', shown().length === 3 && !chips.hidden && chips.querySelectorAll('.filter-chip').length === 1 && !clear.hidden,
                    shown().length + ' rows, chips ' + chips.textContent);
                clear.click();
                check('TBL-5', shown().length === 5 && filter.value === '' && chips.hidden && clear.hidden, shown().length + ' rows, filter ' + filter.value);
                var picker = document.getElementById('pocViewState');
                pocViewState('empty');
                var active = document.querySelector('.page .page-view.active');
                check('VS-1', picker && active.getAttribute('data-view-state') === 'empty' && active.querySelector('.view-state-panel .empty-state'),
                    active ? active.getAttribute('data-view-state') : 'no active section');
                pocViewState('');
                check('VS-2', !active.hasAttribute('data-view-state') && !active.querySelector('.view-state-panel'), 'reset');
                return out;
            }
            """)!;

        var report = await CheckHtmlAsync(html);
        if (!report.Ran)
            return;

        Assert.DoesNotContain(report.Issues, i =>
            i.Contains(PocJsErrors.UncaughtTag) || i.Contains(PocJsErrors.ConsoleErrorTag) || i.Contains("không mở được"));
        Assert.All(report.SelfTestResults, r => Assert.StartsWith("PASS", r));
        Assert.Equal(7, report.SelfTestResults.Count);
    }

    private static string Screen(string view, string? roles = null) =>
        $"<section class=\"page-view{(view == "Đơn của tôi" ? " active" : "")}\" data-view=\"{view}\""
        + (roles == null ? "" : $" data-roles=\"{roles}\"") + ">"
        + $"<h2 class=\"h4\">{view}</h2><p>Nội dung demo của màn {view} với đủ chữ để không bị coi là màn trống.</p>"
        + "<button class=\"btn btn-primary\">Gửi</button></section>";

    [Fact]
    public async Task RealShell_RoleSwitcher_FiltersMenuAndKeepsEveryScreenReachable()
    {
        var html = RealShellPoc(
            ["Nhân viên", "Quản lý"],
            [
                new PocNavItem { Label = "Đơn của tôi" },
                new PocNavItem { Label = "Duyệt đơn", Roles = ["Quản lý"] }
            ],
            Screen("Đơn của tôi") + Screen("Duyệt đơn", "Quản lý"));

        var report = await CheckHtmlAsync(html);
        if (!report.Ran)
            return;

        Assert.Empty(report.Issues);
    }

    [Fact]
    public async Task RealShell_RoleThatOpensNothing_BecomesIssue()
    {
        // Mọi mục menu đều thuộc vai "Quản lý" ⇒ chọn "HR" là sidebar trống trơn: lỗi người xem
        // demo gặp ngay ở cú bấm đầu tiên, và chỉ lượt đổi vai này thấy được.
        var html = RealShellPoc(
            ["Quản lý", "HR"],
            [
                new PocNavItem { Label = "Đơn của tôi", Roles = ["Quản lý"] },
                new PocNavItem { Label = "Duyệt đơn", Roles = ["Quản lý"] }
            ],
            Screen("Đơn của tôi") + Screen("Duyệt đơn"));

        var report = await CheckHtmlAsync(html);
        if (!report.Ran)
            return;

        Assert.Contains(report.Issues, i => i.Contains("SIDEBAR TRỐNG") && i.Contains("HR"));
    }

    // VAI NỀN trên shell thật: ai cũng là nhân viên, nên màn gắn "Employee" mở được với MỌI vai — bản
    // Working Time Monitoring gắn "Time Record List" cho riêng Employee và vai HR mất màn khai giờ của
    // chính mình. Lượt đổi vai cũng không được báo màn đó là "màn của vai khác".
    [Fact]
    public async Task RealShell_BaseRoleScreens_StayOpenForEveryRole()
    {
        var html = RealShellPoc(
            ["Employee", "HR"],
            [
                new PocNavItem { Label = "Đơn của tôi", Roles = ["Employee"] },
                new PocNavItem { Label = "Duyệt đơn", Roles = ["HR"] }
            ],
            Screen("Đơn của tôi", "Employee") + Screen("Duyệt đơn", "HR"));

        var report = await CheckHtmlAsync(html);
        if (!report.Ran)
            return;

        Assert.Empty(report.Issues);
    }

    // MENU GOM NHÓM trên shell thật: các màn danh mục nằm trong một mục xổ xuống (nhóm KHÔNG mở sẵn,
    // vì nhóm đầu tiên mới nhận class "open") vẫn phải bấm được và mở đúng màn của nó. Đây là tầng duy
    // nhất chứng minh việc gom nhóm không làm chết chính lượt CLICK MENU mà nó vừa thu gọn.
    [Fact]
    public async Task RealShell_GroupedCatalogMenu_EveryChildStillOpensItsScreen()
    {
        var html = RealShellPoc(
            ["Nhân viên", "Quản lý"],
            [
                new PocNavItem { Label = "Đơn của tôi" },
                new PocNavItem
                {
                    Label = "Danh mục",
                    Children =
                    [
                        new PocNavItem { Label = "Skill Catalog" },
                        new PocNavItem { Label = "Degree Catalog" },
                        new PocNavItem { Label = "JobTitle Catalog" }
                    ]
                }
            ],
            Screen("Đơn của tôi") + Screen("Skill Catalog") + Screen("Degree Catalog") + Screen("JobTitle Catalog"));

        var report = await CheckHtmlAsync(html);
        if (!report.Ran)
            return;

        Assert.Empty(report.Issues);
    }

    // CÂY LỌC của màn thư viện (window.pocTree) trên shell thật: chọn một nút là chọn cả nhánh, nút cha
    // "chọn một phần" khi nhánh chỉ được chọn một phần, đủ con thì cha tự chọn, và mỗi thay đổi (click hay
    // bằng code) báo onChange đúng một lần. Đây là phần shell giữ thay cho script của agent — nó hỏng thì mọi
    // màn thư viện lọc sai mà không cổng tĩnh nào thấy.
    [Fact]
    public async Task RealShell_FacetTree_SelectsBranches_AndShowsPartialParents()
    {
        var html = RealShellPoc(
            ["Nhân viên"],
            [new PocNavItem { Label = "JD Library" }],
            """
            <section class="page-view active" data-view="JD Library">
              <div class="page-head"><div><h2>JD Library</h2></div></div>
              <div class="library"><aside class="lib-facets"><div class="facet-tree" id="libTree"></div></aside>
              <div class="lib-main"><div class="lib-grid" id="libGrid"><button type="button" class="lib-card">Deputy Manager - ICO</button></div></div></div>
            </section>
            """);
        html = PocTemplate.ReplaceScript(html, """
            var changes = [];
            pocTree('#libTree', [
              { id: 'PC', label: 'HcP/PC', children: [
                { id: 'ICO', label: 'HcP/ICO', children: [{ id: 'ICO1', label: 'HcP/ICO1' }] },
                { id: 'HRL', label: 'HcP/HRL' } ] },
              { id: 'PT', label: 'HcP/PT' }
            ], { onChange: function (ids) { changes.push(ids.length); } });
            function box(id) { return document.querySelector('#libTree li[data-id="' + id + '"] > .ft-row input'); }
            function pocSelfTest() {
              var r = [];
              pocTree.clear('#libTree');
              changes = [];
              box('ICO').click();
              var sel = pocTree.selected('#libTree');
              r.push({ rule: 'BR-1', pass: sel.indexOf('ICO') >= 0 && sel.indexOf('ICO1') >= 0 && sel.indexOf('HRL') < 0, detail: sel.join(',') });
              r.push({ rule: 'BR-2', pass: box('PC').indeterminate && !box('PC').checked, detail: 'parent partly checked' });
              var top = pocTree.selectedNodes('#libTree');
              r.push({ rule: 'BR-3', pass: top.length === 1 && top[0].id === 'ICO' && top[0].label === 'HcP/ICO', detail: JSON.stringify(top) });
              box('HRL').click();
              r.push({ rule: 'BR-4', pass: box('PC').checked && !box('PC').indeterminate && pocTree.selectedNodes('#libTree').length === 1, detail: 'whole branch checked' });
              pocTree.uncheck('#libTree', 'ICO1');
              r.push({ rule: 'BR-5', pass: !box('ICO').checked && !box('PC').checked && box('PC').indeterminate, detail: 'leaf unchecked' });
              pocTree.clear('#libTree');
              r.push({ rule: 'BR-6', pass: pocTree.selected('#libTree').length === 0 && changes.join(',') === '2,4,1,0', detail: 'changes=' + changes.join(',') });
              return r;
            }
            """)!;

        var report = await CheckHtmlAsync(html);
        if (!report.Ran)
            return;

        Assert.Empty(report.Issues);
        Assert.Equal(6, report.SelfTestResults.Count);
        Assert.All(report.SelfTestResults, r => Assert.StartsWith("PASS", r));
    }

    // Ba khối dạng màn còn lại của shell, cùng cách chứng minh: script mẫu gọi đúng API mà prompt POC dạy, và
    // pocSelfTest đo hành vi thật trong Chromium. Hỏng ở đây là MỌI bản demo dùng dạng màn đó hỏng cùng lúc.
    private async Task<PocRuntimeReport> RealShellSelfTestAsync(string view, string content, string script)
    {
        var html = RealShellPoc(["Nhân viên"], [new PocNavItem { Label = view }], content);
        return await CheckHtmlAsync(PocTemplate.ReplaceScript(html, script)!);
    }

    private static void AssertAllRulesPass(PocRuntimeReport report, int rules)
    {
        Assert.Empty(report.Issues);
        Assert.Equal(rules, report.SelfTestResults.Count);
        Assert.All(report.SelfTestResults, r => Assert.StartsWith("PASS", r));
    }

    // list-detail: bấm dòng (data-id) ⇒ đúng một dòng .is-selected + sự kiện poc:select; bấm ô chọn trong dòng
    // không phải chọn; pocSelect chọn bằng code và báo false khi không có id.
    [Fact]
    public async Task RealShell_SplitList_SelectsOneRow_AndAnnouncesIt()
    {
        var report = await RealShellSelfTestAsync("Request Desk", """
            <section class="page-view active" data-view="Request Desk">
              <div class="split"><div class="split-list"><div class="table-responsive"><table class="table" id="reqTable"><tbody>
                <tr data-id="R-1"><td>REQ-0001</td></tr>
                <tr data-id="R-2"><td>REQ-0002</td></tr>
                <tr data-id="R-3"><td><input type="checkbox" class="form-check-input" aria-label="Select REQ-0003"> REQ-0003</td></tr>
              </tbody></table></div></div>
              <aside class="split-detail" id="reqDetail"></aside></div>
            </section>
            """, """
            var picked = [];
            document.addEventListener('poc:select', function (e) { picked.push(e.detail.id); });
            function row(id) { return document.querySelector('#reqTable tr[data-id="' + id + '"]'); }
            function pocSelfTest() {
              var r = [];
              picked = [];
              var ok = pocSelect('#reqTable', 'R-2');
              r.push({ rule: 'BR-1', pass: ok && row('R-2').classList.contains('is-selected') && picked.join() === 'R-2', detail: picked.join() });
              row('R-1').querySelector('td').click();
              r.push({ rule: 'BR-2', pass: row('R-1').classList.contains('is-selected') && !row('R-2').classList.contains('is-selected') && picked.join() === 'R-2,R-1', detail: picked.join() });
              row('R-3').querySelector('input').click();
              r.push({ rule: 'BR-3', pass: !row('R-3').classList.contains('is-selected') && picked.length === 2, detail: picked.join() });
              r.push({ rule: 'BR-4', pass: pocSelect('#reqTable', 'nope') === false, detail: 'unknown id' });
              return r;
            }
            """);
        if (!report.Ran)
            return;

        AssertAllRulesPass(report, 4);
    }

    // wizard: một bước một lúc, trường required của bước chặn Next, validate() trả thông báo thì đứng lại và hiện
    // thông báo, bước đã qua bấm được để quay lại, Finish gọi onFinish.
    [Fact]
    public async Task RealShell_Wizard_ValidatesEachStep_AndFinishesThroughTheHook()
    {
        var report = await RealShellSelfTestAsync("New Request", """
            <section class="page-view active" data-view="New Request">
              <div class="wizard" id="wz">
                <ol class="steps wizard-steps"><li>General</li><li>Items</li><li>Review</li></ol>
                <div class="wizard-panel"><label class="form-label" for="title">Title</label><input class="form-control" id="title" required></div>
                <div class="wizard-panel"><label class="form-label" for="qty">Quantity</label><input class="form-control" id="qty" value="1"></div>
                <div class="wizard-panel"><p>Review</p></div>
                <div class="wizard-foot">
                  <button type="button" class="btn btn-outline-secondary" data-wizard="back">Back</button>
                  <button type="button" class="btn btn-primary" data-wizard="next">Next</button>
                  <button type="button" class="btn btn-primary" data-wizard="finish">Submit Request</button>
                </div>
              </div>
            </section>
            """, """
            var finished = 0;
            pocWizard('#wz', {
              validate: function (i) { return i === 1 && document.getElementById('qty').value === '0' ? 'Quantity must be at least 1' : true; },
              onFinish: function () { finished++; }
            });
            function q(s) { return document.querySelector(s); }
            function pocSelfTest() {
              var r = [];
              pocWizard.reset('#wz');
              finished = 0;
              var lis = document.querySelectorAll('#wz .wizard-steps > li');
              r.push({ rule: 'BR-1', pass: pocWizard.current('#wz') === 0 && q('[data-wizard=back]').hidden && q('[data-wizard=finish]').hidden && !q('[data-wizard=next]').hidden, detail: 'first step' });
              q('[data-wizard=next]').click();
              r.push({ rule: 'BR-2', pass: pocWizard.current('#wz') === 0, detail: 'required title blocks Next' });
              q('#title').value = 'Laptop';
              q('[data-wizard=next]').click();
              r.push({ rule: 'BR-3', pass: pocWizard.current('#wz') === 1 && lis[0].classList.contains('done') && lis[1].classList.contains('current'), detail: 'step 2' });
              q('#qty').value = '0';
              q('[data-wizard=next]').click();
              var err = q('#wz .wizard-error');
              r.push({ rule: 'BR-4', pass: pocWizard.current('#wz') === 1 && !!err && err.textContent.indexOf('Quantity') >= 0, detail: err ? err.textContent : 'no message' });
              q('#qty').value = '2';
              q('[data-wizard=next]').click();
              r.push({ rule: 'BR-5', pass: pocWizard.current('#wz') === 2 && !q('[data-wizard=finish]').hidden && q('[data-wizard=next]').hidden && !q('#wz .wizard-error'), detail: 'last step' });
              lis[0].click();
              r.push({ rule: 'BR-6', pass: pocWizard.current('#wz') === 0, detail: 'back through the stepper' });
              pocWizard.go('#wz', 2);
              q('[data-wizard=finish]').click();
              r.push({ rule: 'BR-7', pass: finished === 1, detail: 'finished=' + finished });
              return r;
            }
            """);
        if (!report.Ran)
            return;

        AssertAllRulesPass(report, 7);
    }

    // calendar: lưới bắt đầu thứ Hai, mục nằm đúng ngày (kể cả trải nhiều ngày), quá 3 mục thì "+n more", bấm
    // mục / bấm ngày gọi đúng hook, chuyển tháng, và vẽ lại giữ tháng người xem đang mở.
    [Fact]
    public async Task RealShell_Calendar_PlacesEventsOnTheirDays_AndNavigatesMonths()
    {
        var report = await RealShellSelfTestAsync("Team Calendar", """
            <section class="page-view active" data-view="Team Calendar">
              <div class="calendar" id="cal"></div>
            </section>
            """, """
            var clicked = null, dayClicked = null;
            var OPTS = {
              month: '2026-06',
              events: [
                { id: 'B-1', date: '2026-06-03', time: '09:00', title: 'Room A', tone: 'success' },
                { id: 'B-2', date: '2026-06-10', end: '2026-06-12', title: 'Audit week', tone: 'info' },
                { id: 'B-3', date: '2026-06-03', title: 'Room B' },
                { id: 'B-4', date: '2026-06-03', title: 'Room C' },
                { id: 'B-5', date: '2026-06-03', title: 'Room D' }
              ],
              onEventClick: function (ev) { clicked = ev.id; },
              onDayClick: function (d) { dayClicked = d; }
            };
            pocCalendar('#cal', OPTS);
            function cell(d) { return document.querySelector('#cal .cal-day[data-date="' + d + '"]'); }
            function pocSelfTest() {
              var r = [];
              pocCalendar('#cal', OPTS);
              var days = document.querySelectorAll('#cal .cal-day');
              r.push({ rule: 'BR-1', pass: days.length === 35 && days[0].getAttribute('data-date') === '2026-06-01', detail: days.length + ' cells from ' + days[0].getAttribute('data-date') });
              var c3 = cell('2026-06-03');
              r.push({ rule: 'BR-2', pass: c3.querySelectorAll('.cal-event').length === 3 && c3.querySelector('.cal-more').textContent === '+1 more' && c3.querySelector('.cal-event').classList.contains('tone-success'), detail: c3.textContent });
              r.push({ rule: 'BR-3', pass: ['2026-06-10', '2026-06-11', '2026-06-12'].every(function (d) { return !!cell(d).querySelector('.cal-event'); }) && !cell('2026-06-13').querySelector('.cal-event'), detail: 'multi-day event' });
              c3.querySelector('.cal-event').click();
              c3.click();
              r.push({ rule: 'BR-4', pass: clicked === 'B-1' && dayClicked === '2026-06-03', detail: clicked + ' / ' + dayClicked });
              document.querySelector('#cal [data-cal=next]').click();
              r.push({ rule: 'BR-5', pass: pocCalendar.month('#cal') === '2026-07' && document.querySelector('#cal .cal-title').textContent === 'July 2026', detail: pocCalendar.month('#cal') });
              pocCalendar('#cal', { events: [] });
              r.push({ rule: 'BR-6', pass: pocCalendar.month('#cal') === '2026-07', detail: 'redraw keeps the month' });
              return r;
            }
            """);
        if (!report.Ran)
            return;

        AssertAllRulesPass(report, 6);
    }

    // master-data: engine CRUD chạy danh mục — giá trị bị NGỪNG DÙNG chứ không xoá, ô tìm lọc bảng, tên trùng bị
    // chặn, dropdown nghiệp vụ chỉ liệt kê giá trị đang dùng và cập nhật theo danh mục, guard chặn ngừng dùng.
    [Fact]
    public async Task RealShell_CatalogEngine_RetiresValues_AndFeedsBusinessDropdowns()
    {
        var report = await RealShellSelfTestAsync("Master Data", """
            <section class="page-view active" data-view="Master Data">
              <input type="search" class="form-control" data-crud-search="skill" id="skillSearch" aria-label="Search skills">
              <button type="button" class="btn btn-outline-secondary" data-crud-reset="skill" id="skillReset">Restore sample data</button>
              <div class="table-responsive"><table class="table" id="skillTable" data-crud-table="skill" data-crud-status="status">
                <thead><tr><th data-field="name">Skill</th><th data-field="status">Status</th><th data-actions>Actions</th></tr></thead>
                <tbody><tr><td>Problem Solving</td><td>Active</td></tr><tr><td>Coaching</td><td>Active</td></tr><tr><td>Legacy</td><td>Inactive</td></tr></tbody>
              </table></div>
              <form data-crud-form="skill" data-crud-unique="name" id="skillForm"><input class="form-control" name="name" id="skillName" required aria-label="Skill"><button type="submit" class="btn btn-primary">Save</button></form>
              <select class="form-select" id="jdSkill" data-crud-options="skill:name" aria-label="Skill"><option value="">-- Select Skill --</option></select>
            </section>
            """, """
            var changes = 0;
            document.addEventListener('poc:crudchange', function (e) { if (e.detail.entity === 'skill') changes++; });
            pocCrud.guard('skill', function (rec, action) { return rec.name === 'Coaching' && action === 'deactivate' ? 'Used by 2 JDs' : null; });
            function rows() { return document.querySelectorAll('#skillTable tbody tr[data-id]'); }
            function rowOf(name) { return Array.prototype.find.call(rows(), function (r) { return r.cells[0].textContent.trim() === name; }); }
            function options() { return Array.prototype.map.call(document.querySelectorAll('#jdSkill option'), function (o) { return o.value; }).join('|'); }
            function pocSelfTest() {
              var r = [];
              document.getElementById('skillSearch').value = '';
              document.getElementById('skillReset').click();
              changes = 0;
              var legacy = rowOf('Legacy');
              r.push({ rule: 'BR-1', pass: legacy.classList.contains('is-inactive') && !!legacy.querySelector('[data-crud-toggle]') && !document.querySelector('#skillTable [data-crud-delete]'), detail: legacy.innerHTML });
              r.push({ rule: 'BR-2', pass: options() === '|Problem Solving|Coaching', detail: options() });
              rowOf('Problem Solving').querySelector('[data-crud-toggle]').click();
              r.push({ rule: 'BR-3', pass: rowOf('Problem Solving').classList.contains('is-inactive') && options() === '|Coaching' && changes === 1, detail: options() + ' changes=' + changes });
              rowOf('Coaching').querySelector('[data-crud-toggle]').click();
              r.push({ rule: 'BR-4', pass: !rowOf('Coaching').classList.contains('is-inactive') && changes === 1, detail: 'guard blocks deactivation' });
              document.getElementById('skillName').value = 'coaching';
              document.getElementById('skillForm').requestSubmit();
              r.push({ rule: 'BR-5', pass: rows().length === 3 && !document.getElementById('skillName').validity.valid, detail: 'duplicate blocked' });
              document.getElementById('skillName').value = 'Negotiation';
              document.getElementById('skillName').dispatchEvent(new Event('input', { bubbles: true }));
              document.getElementById('skillForm').requestSubmit();
              var added = pocCrud.records('skill').filter(function (x) { return x.name === 'Negotiation'; })[0];
              r.push({ rule: 'BR-6', pass: !!added && added.status === 'Active' && options().indexOf('Negotiation') >= 0, detail: options() });
              document.getElementById('skillSearch').value = 'nego';
              document.getElementById('skillSearch').dispatchEvent(new Event('input', { bubbles: true }));
              r.push({ rule: 'BR-7', pass: rows().length === 1 && rows()[0].cells[0].textContent.trim() === 'Negotiation', detail: rows().length + ' rows' });
              r.push({ rule: 'BR-8', pass: pocCrud.records('skill', { activeOnly: true }).length === 2, detail: 'active records' });
              return r;
            }
            """);
        if (!report.Ran)
            return;

        AssertAllRulesPass(report, 8);
    }

    // queue: tuổi của việc chờ đổi màu theo ngưỡng, chọn hàng loạt giữ "chọn tất cả" và thanh thao tác đúng, vẽ
    // lại bảng thì thanh ẩn, số trên menu đặt/gỡ được và cộng lên tiêu đề nhóm.
    [Fact]
    public async Task RealShell_QueueKit_AgesItems_SelectsInBulk_AndCountsOnTheMenu()
    {
        var html = RealShellPoc(
            ["Nhân viên"],
            [
                new PocNavItem { Label = "Approval Queue" },
                new PocNavItem { Label = "Approvals", Children = [new PocNavItem { Label = "Leave Queue" }] }
            ],
            """
            <section class="page-view active" data-view="Approval Queue">
              <div class="bulk-bar" data-bulk-for="#qTable" hidden><span class="bulk-count"></span><button class="btn btn-primary btn-sm" data-no-toast>Approve Selected</button><button class="btn btn-link btn-sm" data-bulk-clear data-no-toast>Clear</button></div>
              <div class="table-responsive"><table class="table" id="qTable" data-bulk>
                <thead><tr><th class="check-col"><input type="checkbox" class="form-check-input" data-bulk-all aria-label="Select all"></th><th>Request</th></tr></thead>
                <tbody id="qBody"></tbody>
              </table></div>
            </section>
            <section class="page-view" data-view="Leave Queue"><h2>Leave Queue</h2><p>Đơn nghỉ phép đang chờ duyệt của bộ phận.</p></section>
            """);
        html = PocTemplate.ReplaceScript(html, """
            function render() {
              document.getElementById('qBody').innerHTML = ['Q-1', 'Q-2', 'Q-3'].map(function (id) {
                return '<tr data-id="' + id + '"><td class="check-col"><input type="checkbox" class="form-check-input" data-bulk-row aria-label="Select ' + id + '"></td><td>' + id + '</td></tr>';
              }).join('');
            }
            render();
            function box(i) { return document.querySelectorAll('#qBody input[data-bulk-row]')[i]; }
            function bar() { return document.querySelector('.bulk-bar'); }
            function badge(label) {
              var item = Array.prototype.find.call(document.querySelectorAll('.sidebar-nav .nav-item'), function (n) { var l = n.querySelector('.nav-label'); return l && l.textContent.trim() === label; });
              var b = item && item.querySelector(':scope > .nav-badge');
              return b ? b.textContent : '';
            }
            function pocSelfTest() {
              var r = [];
              var fresh = pocAge(pocDaysAgo(0)), warn = pocAge(pocDaysAgo(3)), late = pocAge(pocDaysAgo(6), { warn: 2, overdue: 5 });
              r.push({ rule: 'BR-1', pass: fresh.indexOf('Today') >= 0 && fresh.indexOf('is-') < 0 && warn.indexOf('is-warn') >= 0 && warn.indexOf('3 days') >= 0 && late.indexOf('is-bad') >= 0, detail: fresh + warn + late });
              render();
              box(0).click();
              var all = document.querySelector('#qTable input[data-bulk-all]');
              r.push({ rule: 'BR-2', pass: !bar().hidden && bar().querySelector('.bulk-count').textContent === '1 selected' && all.indeterminate, detail: bar().textContent });
              all.click();
              r.push({ rule: 'BR-3', pass: pocBulk.selected('#qTable').join() === 'Q-1,Q-2,Q-3' && all.checked && !all.indeterminate, detail: pocBulk.selected('#qTable').join() });
              bar().querySelector('[data-bulk-clear]').click();
              r.push({ rule: 'BR-4', pass: bar().hidden && pocBulk.selected('#qTable').length === 0, detail: 'cleared' });
              box(1).click();
              render(); // the bar hides once the shell's observer sees the new rows — checked by pocScenarios below
              pocNavBadge('Approval Queue', 3);
              pocNavBadge('Leave Queue', 2);
              r.push({ rule: 'BR-5', pass: badge('Approval Queue') === '3' && badge('Approvals') === '2', detail: badge('Approval Queue') + '/' + badge('Approvals') });
              pocNavBadge('Approval Queue', 0);
              r.push({ rule: 'BR-6', pass: badge('Approval Queue') === '' && badge('Approvals') === '2', detail: 'removed' });
              pocNavBadge('Approval Queue', 3);
              return r;
            }
            function pocScenarios() {
              return [{ title: 'Bar hides after re-render', pass: bar().hidden, detail: 'bar hidden=' + bar().hidden }];
            }
            """)!;

        var report = await CheckHtmlAsync(html);
        if (!report.Ran)
            return;

        AssertAllRulesPass(report, 6);
        var scenario = Assert.Single(report.ScenarioResults);
        Assert.StartsWith("PASS", scenario);
    }

    // Mục menu mang số việc đang chờ (pocNavBadge) vẫn được lượt lái UAT nhận đúng tên màn: số đếm nằm ngoài
    // .nav-label, nhưng innerText của cả mục là "Approval Queue 3".
    [Fact]
    public async Task UatDrive_OpensScreen_WhoseMenuItemCarriesACount()
    {
        var html = RealShellPoc(
            ["Nhân viên", "Quản lý"],
            [new PocNavItem { Label = "Đơn của tôi" }, new PocNavItem { Label = "Approval Queue" }],
            Screen("Đơn của tôi") + Screen("Approval Queue"));
        html = PocTemplate.ReplaceScript(html, "pocNavBadge('Approval Queue', 3);")!;

        var report = await DriveAsync(html, Scenario("Mở hàng chờ", "Mở màn hình \"Approval Queue\""));
        if (!report.Ran)
            return;

        var driven = Assert.Single(report.UatDriveResults);
        Assert.True(driven.Pass, driven.Detail);
    }

    // ===== LƯỢT BẤM THỬ THEO KỊCH BẢN NGHIỆM THU trên SHELL THẬT =====
    // Cả bốn test dưới đây chạy trên chính vỏ POC thật (poc-shell): đây là tầng duy nhất chứng minh lượt lái
    // nhìn thấy đúng những điều khiển mà người nghiệm thu sẽ bấm. Ba test đầu là ba đường cổng này từng
    // báo oan "nút chưa nối logic" cho một POC làm đúng; test cuối giữ lại tín hiệu thật.

    [Fact]
    public async Task UatDrive_OpensScreen_ThroughMenuItemInsideCollapsedGroup()
    {
        // Mục menu là <div class="nav-item"> nên không nằm trong tập button/a/.btn, và mục của nhóm chưa
        // xổ còn không có cả innerText — bước "Mở màn hình X" vì thế từng không khớp được gì.
        var html = RealShellPoc(
            ["Nhân viên", "Quản lý"],
            [
                new PocNavItem { Label = "Đơn của tôi" },
                new PocNavItem
                {
                    Label = "Danh mục",
                    Children =
                    [
                        new PocNavItem { Label = "Skill Catalog" },
                        new PocNavItem { Label = "Degree Catalog" }
                    ]
                }
            ],
            Screen("Đơn của tôi") + Screen("Skill Catalog") + Screen("Degree Catalog"));

        var report = await DriveAsync(html, Scenario("Xem danh mục kỹ năng", "Mở màn hình \"Skill Catalog\""));
        if (!report.Ran)
            return;

        var driven = Assert.Single(report.UatDriveResults);
        Assert.True(driven.Pass, driven.Detail);
    }

    [Fact]
    public async Task UatDrive_ScreenNamedAfterARole_DoesNotClickTheRoleButtonInstead()
    {
        // "HRBP Approval" chứa "HRBP": khi bước không khớp được mục menu, khớp NGƯỢC bấm trúng nút vai
        // HRBP — vai vừa chọn ở bước trước — rồi chấm cú no-op đó là nút chết. Đúng lớp báo oan đã đánh
        // trượt cả 5 kịch bản của một POC chạy được.
        var html = RealShellPoc(
            ["Manager", "HRBP"],
            [
                new PocNavItem { Label = "Đơn của tôi" },
                new PocNavItem { Label = "HRBP Approval", Roles = ["HRBP"] }
            ],
            Screen("Đơn của tôi") + Screen("HRBP Approval", "HRBP"));

        var report = await DriveAsync(html, Scenario(
            "HRBP duyệt JD",
            "Chọn vai \"HRBP\" ở khối VIEW AS",
            "Mở màn hình \"HRBP Approval\""));
        if (!report.Ran)
            return;

        var driven = Assert.Single(report.UatDriveResults);
        Assert.True(driven.Pass, driven.Detail);
        Assert.DoesNotContain(report.Issues, i => i.Contains("KHÔNG thao tác được"));
    }

    [Fact]
    public async Task UatDrive_ReSelectingTheRoleTheDemoOpensWith_IsNotADeadButton()
    {
        // Vai ĐẦU TIÊN là vai demo mở lên, nên bước 1 "chọn vai Manager" bấm lại đúng nút đang active:
        // không đổi màn, không đổi vai — no-op ĐÚNG, không phải nút chưa nối logic.
        var html = RealShellPoc(
            ["Manager", "HRBP"],
            [new PocNavItem { Label = "Đơn của tôi" }, new PocNavItem { Label = "Duyệt đơn" }],
            Screen("Đơn của tôi") + Screen("Duyệt đơn"));

        var report = await DriveAsync(html, Scenario(
            "Manager gửi JD",
            "Chọn vai \"Manager\" ở khối VIEW AS",
            "Mở màn hình \"Duyệt đơn\""));
        if (!report.Ran)
            return;

        var driven = Assert.Single(report.UatDriveResults);
        Assert.True(driven.Pass, driven.Detail);
    }

    [Fact]
    public async Task UatDrive_ButtonWithNoLogic_IsStillReported()
    {
        // Rào chắn cho ba test trên: nới tập điều khiển và thêm nhánh bỏ qua KHÔNG được làm cổng này
        // im lặng trước cái nó sinh ra để bắt — nút có nhãn, bấm được, mà màn hình đứng yên.
        var html = RealShellPoc(
            ["Nhân viên", "Quản lý"],
            [new PocNavItem { Label = "Đơn của tôi" }],
            Screen("Đơn của tôi"));

        var report = await DriveAsync(html, Scenario("Gửi đơn", "Bấm \"Gửi\" để nộp đơn"));
        if (!report.Ran)
            return;

        var driven = Assert.Single(report.UatDriveResults);
        Assert.False(driven.Pass);
        Assert.Contains("chưa nối logic", driven.Detail);
        Assert.Contains(PocUatCoverage.Check(
                new UatScenarioSet { Scenarios = { Scenario("Gửi đơn", "Bấm \"Gửi\" để nộp đơn") } },
                report.Ran, report.ScenarioResults, report.UatDriveResults, scriptBody: null),
            i => i.Contains("KHÔNG thao tác được") && i.Contains("Gửi đơn"));
    }

    // Hai tính chất của đường NEO trong MỘT lượt kiểm: mỗi CheckAsync là cả một battery (đi màn hình,
    // lái UAT, click menu, đổi vai, lượt mobile) nên tách làm hai test là trả giá gấp đôi cho cùng một
    // bản demo — và bộ test này đã đủ nặng để một lượt tải trang chạm trần 15s khi máy bận.
    private const string AnchorPoc = """
        <section class="page-view active" data-view="Đơn của tôi">
          <h2 class="h4">Đơn của tôi</h2>
          <p>Nội dung demo của màn Đơn của tôi với đủ chữ để không bị coi là màn trống.</p>
          <button class="btn">Gửi</button>
          <button class="btn" data-uat="1.1" onclick="document.getElementById('kq1').textContent='Đã gửi'">Gửi</button>
          <p id="kq1">Chưa gửi</p>
        </section>
        <section class="page-view" data-view="Đơn đã nộp">
          <h2 class="h4">Đơn đã nộp</h2>
          <p>Nội dung demo của màn Đơn đã nộp với đủ chữ để không bị coi là màn trống.</p>
          <span data-uat="2.1">Trạng thái đơn</span>
          <button class="btn" onclick="document.getElementById('kq2').textContent='Đã thu hồi'">Thu hồi</button>
          <p id="kq2">Đang chờ</p>
        </section>
        """;

    [Fact]
    public async Task UatDrive_UsesTheAnchorFirst_AndFallsBackToLabelsWhenTheAnchorIsNotClickable()
    {
        var html = RealShellPoc(
            ["Nhân viên"],
            [new PocNavItem { Label = "Đơn của tôi" }, new PocNavItem { Label = "Đơn đã nộp" }],
            AnchorPoc);

        var report = await DriveAsync(
            html,
            // Kịch bản 1: màn hình có HAI nút cùng nhãn "Gửi" — một mồi nhử CHẾT đứng trước, nút thật mang
            // neo 1.1. Lượt đoán theo nhãn luôn chọn cái đầu tiên khớp, tức là mồi nhử, và chấm cú no-op
            // đó là "nút chết". Pass ⇒ đã bấm theo neo chứ không theo chữ.
            Scenario("Gửi đơn", "Bấm \"Gửi\" để nộp đơn"),
            // Kịch bản 2: neo 2.1 trỏ vào chỗ HIỂN THỊ kết quả (đúng quy ước của bước kiểm tra) nên không
            // bấm được. Đường neo phải nhường lại cho lượt khớp nhãn, nếu không việc thêm neo lại làm
            // CHÍNH cổng này mù đi. Nút "Thu hồi" là thứ duy nhất bấm được: pass ⇒ đã rơi xuống khớp nhãn.
            new UatScenario
            {
                Title = "Thu hồi đơn",
                Screen = "Đơn đã nộp",
                Steps = new List<string> { "Bấm \"Thu hồi\" trên đơn đang chờ" }
            });
        if (!report.Ran)
            return;

        Assert.Equal(2, report.UatDriveResults.Count);
        Assert.All(report.UatDriveResults, x => Assert.True(x.Pass, $"{x.Title}: {x.Detail}"));
    }

    // ---- Lái theo KẾ HOẠCH THAO TÁC (UatScenario.StepActions) ----
    // Hai ca thật sinh ra kế hoạch thao tác — cả hai từng bị cổng UAT chấm gãy trên một POC chạy đúng, mở
    // hai vòng tự sửa (33 lời gọi model) và agent "sửa" bằng cách thêm nút giả mang đúng chữ máy tìm:
    //   1. "Nhập Name là 'Recruitment Specialist' … bấm Save": giá trị cần GÕ bị tìm như nhãn nút.
    //   2. "Mở 'JD List' và bấm vào dòng JD-009": máy chỉ bấm vế đầu, bước sau báo thiếu điều khiển vì nó
    //      nằm ở màn chi tiết máy chưa bao giờ mở.

    // Máy đã cấu hình Chromium (POC_BROWSER_PATH) mà lượt kiểm vẫn bị bỏ qua là lỗi hạ tầng của chính test —
    // không được im lặng "pass" như trên máy không có browser.
    private static bool RanWhenConfigured(PocRuntimeReport report)
    {
        if (BrowserPath != null)
            Assert.True(report.Ran, report.SkipReason);
        return report.Ran;
    }

    private static UatAction Do(string kind, string target, string value = "") =>
        new() { Kind = kind, Target = target, Value = value };

    private static UatScenario Plan(string title, params (string Text, UatAction[] Actions)[] steps) => new()
    {
        Title = title,
        Steps = steps.Select(s => s.Text).ToList(),
        StepActions = steps.Select(s => s.Actions.ToList()).ToList()
    };

    // Màn danh mục: nút Thêm mở form (ẩn/hiện bằng style, không cần Bootstrap từ CDN), ô Tên có <label for>,
    // Lưu thêm một dòng mang đúng chữ vừa gõ. Màn danh sách: dòng bắt click bằng addEventListener (không lộ
    // ra qua selector nào) mở màn chi tiết KHÔNG có trên menu.
    private const string PlanPoc = """
        <section class="page-view active" data-view="Danh mục">
          <h2 class="h4">Danh mục</h2>
          <button class="btn btn-primary" onclick="document.getElementById('frm').style.display='block'">Thêm</button>
          <div id="frm" style="display:none">
            <label for="nm">Tên *</label><input id="nm" class="form-control">
            <button class="btn btn-success" onclick="var t=document.getElementById('nm').value;var r=document.createElement('tr');r.innerHTML='<td>'+t+'</td><td>Active</td>';document.getElementById('tb').appendChild(r)">Lưu</button>
          </div>
          <table class="table"><tbody id="tb"><tr><td>Kế toán</td><td>Active</td></tr></tbody></table>
          <button class="btn btn-outline-secondary">Gửi</button>
        </section>
        <section class="page-view" data-view="Danh sách">
          <h2 class="h4">Danh sách</h2>
          <table class="table"><tbody>
            <tr class="jd-row" data-code="ĐƠN-08"><td>ĐƠN-08</td><td>Đã duyệt</td></tr>
            <tr class="jd-row" data-code="ĐƠN-09"><td>ĐƠN-09</td><td>Bị từ chối</td></tr>
          </tbody></table>
        </section>
        <section class="page-view" data-view="Chi tiết">
          <h2 class="h4">Chi tiết <span id="code"></span></h2>
          <h5>Lịch sử phiên bản</h5>
          <table class="table"><thead><tr><th>Phiên bản</th><th>Lý do từ chối</th></tr></thead>
            <tbody><tr><td>1</td><td>Ngày hiệu lực chưa đúng kế hoạch</td></tr></tbody></table>
          <button class="btn btn-outline-secondary" onclick="window.pocNavigate('Danh sách')">Quay lại</button>
        </section>
        <script>
          document.querySelectorAll('.jd-row').forEach(function (row) {
            row.addEventListener('click', function () {
              document.getElementById('code').textContent = row.dataset.code;
              window.pocNavigate('Chi tiết');
            });
          });
        </script>
        """;

    private static string PlanShell() => RealShellPoc(
        ["HR", "Quản lý"],
        [new PocNavItem { Label = "Danh mục" }, new PocNavItem { Label = "Danh sách" }],
        PlanPoc);

    [Fact]
    public async Task PlanDrive_TypesTheValueIntoTheLabelledField_InsteadOfLookingForAButtonNamedAfterIt()
    {
        var report = await DriveAsync(PlanShell(), Plan("Thêm một giá trị danh mục",
            ("Chọn vai \"HR\" ở VIEW AS", [Do(UatActionKind.Role, "HR")]),
            ("Mở màn hình 'Danh mục' và bấm «Thêm»", [Do(UatActionKind.Open, "Danh mục"), Do(UatActionKind.Click, "Thêm")]),
            ("Nhập Tên là 'Chuyên viên tuyển dụng', bấm «Lưu»",
                [Do(UatActionKind.Fill, "Tên", "Chuyên viên tuyển dụng"), Do(UatActionKind.Click, "Lưu")]),
            ("Kiểm tra dòng 'Chuyên viên tuyển dụng' xuất hiện", [Do(UatActionKind.Check, "Chuyên viên tuyển dụng")])));
        if (!RanWhenConfigured(report))
            return;

        var driven = Assert.Single(report.UatDriveResults);
        Assert.True(driven.Pass, driven.Detail);
        Assert.Contains("5 thao tác chạy được", driven.Detail);
        Assert.DoesNotContain("không kết luận", driven.Detail);
        Assert.DoesNotContain("lưu ý", driven.Detail);
    }

    // Ca thật (JD Library 2, 2026-12-01): bước "ký lên bản in giấy — ngoài phần mềm" có kế hoạch rỗng, đúng như
    // prompt sinh UAT dặn. Lượt lái từng lùi về đoán theo câu chữ, khớp ngược trúng mục «HoD» ở VIEW AS, đổi vai,
    // và bước sau báo thiếu nút — hai vòng tự sửa cho một POC không có lỗi. Bước đó phải được bỏ qua.
    [Fact]
    public async Task PlanDrive_SkipsAnOffAppStep_InsteadOfGuessingAControlFromItsSentence()
    {
        var html = RealShellPoc(
            ["HR", "HoD"],
            [new PocNavItem { Label = "Danh mục" }, new PocNavItem { Label = "Danh sách" }],
            PlanPoc);
        var report = await DriveAsync(html, Plan("Thêm một giá trị sau khi ký giấy",
            ("Chọn vai \"HR\" ở VIEW AS", [Do(UatActionKind.Role, "HR")]),
            ("Mở màn hình 'Danh mục' và bấm «Thêm»", [Do(UatActionKind.Open, "Danh mục"), Do(UatActionKind.Click, "Thêm")]),
            ("Nhân viên và HoD ký lên bản in giấy — bước này làm ngoài phần mềm", []),
            ("Nhập Tên là 'Chuyên viên tuyển dụng', bấm «Lưu»",
                [Do(UatActionKind.Fill, "Tên", "Chuyên viên tuyển dụng"), Do(UatActionKind.Click, "Lưu")]),
            ("Kiểm tra dòng 'Chuyên viên tuyển dụng' xuất hiện", [Do(UatActionKind.Check, "Chuyên viên tuyển dụng")])));
        if (!RanWhenConfigured(report))
            return;

        var driven = Assert.Single(report.UatDriveResults);
        Assert.True(driven.Pass, driven.Detail);
        // Đúng 5 thao tác của kế hoạch — không thêm cú bấm «HoD» nào đoán ra từ câu bước ngoài phần mềm.
        Assert.Contains("5 thao tác chạy được", driven.Detail);
        Assert.DoesNotContain("không kết luận", driven.Detail);
    }

    [Fact]
    public async Task PlanDrive_DoesEveryActionOfAStep_AndReachesAScreenThatIsNotInTheMenu()
    {
        var report = await DriveAsync(PlanShell(), Plan("Xem chi tiết và lịch sử",
            ("Mở màn hình 'Danh sách' và bấm vào dòng ĐƠN-09",
                [Do(UatActionKind.Open, "Danh sách"), Do(UatActionKind.Click, "ĐƠN-09")]),
            ("Kiểm tra bảng 'Lịch sử phiên bản' có lý do từ chối",
                [Do(UatActionKind.Check, "Lịch sử phiên bản"), Do(UatActionKind.Check, "Ngày hiệu lực chưa đúng kế hoạch")]),
            ("Bấm «Quay lại» và kiểm tra trở về danh sách",
                [Do(UatActionKind.Click, "Quay lại"), Do(UatActionKind.Check, "ĐƠN-08")])));
        if (!RanWhenConfigured(report))
            return;

        var driven = Assert.Single(report.UatDriveResults);
        Assert.True(driven.Pass, driven.Detail);
        // open + bấm dòng + Quay lại; không màn nào phải "mở thẳng", không bước kiểm tra nào trượt.
        Assert.Contains("3 thao tác chạy được", driven.Detail);
        Assert.DoesNotContain("không kết luận", driven.Detail);
        Assert.DoesNotContain("lưu ý", driven.Detail);
    }

    [Fact]
    public async Task PlanDrive_MissingControl_IsReported_WithThePathTheMachineTook()
    {
        var report = await DriveAsync(PlanShell(), Plan("Xuất danh sách",
            ("Mở màn hình 'Danh sách' và bấm «Xuất Excel»",
                [Do(UatActionKind.Open, "Danh sách"), Do(UatActionKind.Click, "Xuất Excel")])));
        if (!RanWhenConfigured(report))
            return;

        var driven = Assert.Single(report.UatDriveResults);
        Assert.False(driven.Pass);
        Assert.Contains("«Xuất Excel»", driven.Detail);
        Assert.Contains("trước đó máy đã: mở màn «Danh sách»", driven.Detail);
    }

    [Fact]
    public async Task PlanDrive_DeadButton_IsReported()
    {
        var report = await DriveAsync(PlanShell(), Plan("Gửi danh mục",
            ("Mở màn hình 'Danh mục' và bấm «Gửi»", [Do(UatActionKind.Open, "Danh mục"), Do(UatActionKind.Click, "Gửi")])));
        if (!RanWhenConfigured(report))
            return;

        var driven = Assert.Single(report.UatDriveResults);
        Assert.False(driven.Pass);
        Assert.Contains("nút chưa nối logic", driven.Detail);
    }

    // Kịch bản viết ngày giờ như người đọc; ô ngày giờ của trình duyệt chỉ nhận ISO. Ca thật: "2026-12-27 17:00" bị ô
    // datetime-local chuẩn hoá thành "2026-12-27T17:00", so chữ thấy khác nên máy ngừng chấm cả phần sau của kịch bản.
    [Fact]
    public async Task PlanDrive_FillsNativeDateAndTimeFields_FromHumanReadableValues()
    {
        const string form = """
            <section class="page-view active" data-view="Danh mục">
              <h2 class="h4">Danh mục</h2>
              <label for="d">Ngày</label><input id="d" type="date">
              <label for="a">Bắt đầu</label><input id="a" type="datetime-local">
              <label for="b">Kết thúc</label><input id="b" type="datetime-local">
              <label for="t">Giờ họp</label><input id="t" type="time">
              <label for="m">Kỳ lương</label><input id="m" type="month">
              <button class="btn btn-primary" onclick="document.getElementById('out').textContent=['d','a','b','t','m'].map(function(i){return document.getElementById(i).value}).join('|')">Lưu</button>
              <p id="out"></p>
            </section>
            """;
        var html = RealShellPoc(["HR"], [new PocNavItem { Label = "Danh mục" }], form);
        var report = await DriveAsync(html,
            Plan("Nhập đủ", ("Nhập rồi lưu",
            [
                Do(UatActionKind.Fill, "Ngày", "20/12/2026"),
                Do(UatActionKind.Fill, "Bắt đầu", "2026-12-27 17:00"),
                Do(UatActionKind.Fill, "Kết thúc", "27/12/2026 8:30 PM"),
                Do(UatActionKind.Fill, "Giờ họp", "9:05"),
                Do(UatActionKind.Fill, "Kỳ lương", "12/2026"),
                Do(UatActionKind.Click, "Lưu"),
                Do(UatActionKind.Check, "2026-12-20|2026-12-27T17:00|2026-12-27T20:30|09:05|2026-12")
            ])),
            // Ô ngày-giờ mà kịch bản chỉ ghi ngày: máy không tự bịa giờ, và nói ra là chỉ chấm được một phần.
            Plan("Thiếu giờ", ("Nhập", [Do(UatActionKind.Fill, "Bắt đầu", "27/12/2026")])));
        if (!RanWhenConfigured(report))
            return;

        var full = report.UatDriveResults.Single(r => r.Title == "Nhập đủ");
        Assert.True(full.Pass, full.Detail);
        Assert.False(full.Partial, full.Detail);
        Assert.DoesNotContain("chưa thấy", full.Detail);
        Assert.True(report.UatDriveResults.Single(r => r.Title == "Thiếu giờ").Partial);
    }

    // Máy không làm được một thao tác (ô "Ghi chú" không có) ⇒ trang có thể không ở trạng thái kịch bản giả
    // định: điều khiển "thiếu" ở bước sau KHÔNG được kết luận là khuyết tật.
    [Fact]
    public async Task PlanDrive_AfterAnActionTheMachineCouldNotDo_NothingIsConcluded()
    {
        var report = await DriveAsync(PlanShell(), Plan("Ghi chú cho danh mục",
            ("Mở màn hình 'Danh mục', nhập Ghi chú 'abc'",
                [Do(UatActionKind.Open, "Danh mục"), Do(UatActionKind.Fill, "Ghi chú", "abc")]),
            ("Bấm «Duyệt ghi chú»", [Do(UatActionKind.Click, "Duyệt ghi chú")])));
        if (!RanWhenConfigured(report))
            return;

        var driven = Assert.Single(report.UatDriveResults);
        Assert.True(driven.Pass, driven.Detail);
        Assert.Contains("không kết luận được từ bước 1", driven.Detail);
    }

    // Neo đặt trên một KHỐI gánh nhiều bước: trước đây lượt lái bấm nút ĐẦU TIÊN trong khối (ở đây là nút
    // "Xóa" chết) rồi chấm nút chết. Nay chỉ nhận điều khiển bên trong mang đúng nhãn của bước.
    [Fact]
    public async Task UatDrive_AnchorOnAContainer_DoesNotClickItsFirstButton()
    {
        var html = RealShellPoc(
            ["Nhân viên"],
            [new PocNavItem { Label = "Đơn của tôi" }],
            """
            <section class="page-view active" data-view="Đơn của tôi">
              <div data-uat="1.1 2.3">
                <button class="btn">Xóa</button>
                <button class="btn" onclick="document.getElementById('st').textContent='Đã duyệt'">Duyệt</button>
              </div>
              <p id="st">Chờ duyệt</p>
            </section>
            """);

        var report = await DriveAsync(html, Scenario("Duyệt đơn", "Bấm \"Duyệt\" ở đơn đang chờ"));
        if (!RanWhenConfigured(report))
            return;

        var driven = Assert.Single(report.UatDriveResults);
        Assert.True(driven.Pass, driven.Detail);
    }

    // Bộ kịch bản cũ (chỉ câu chữ): ngoặc «…» cũng là nhãn, và câu nêu NHIỀU nhãn (dữ liệu + thao tác) không
    // được kết luận "thiếu điều khiển" — máy chỉ bấm được một thứ.
    [Fact]
    public async Task LegacyDrive_GuillemetsAreLabels_AndMultiLabelStepsAreNotConcluded()
    {
        var report = await DriveAsync(PlanShell(),
            new UatScenario { Title = "Thêm", Screen = "Danh mục", Steps = ["Bấm «Thêm»"] },
            new UatScenario { Title = "Nhập", Screen = "Danh mục", Steps = ["Nhập Tên là 'Chuyên viên tuyển dụng', bấm 'Lưu'"] });
        if (!RanWhenConfigured(report))
            return;

        Assert.Equal(2, report.UatDriveResults.Count);
        Assert.True(report.UatDriveResults[0].Pass, report.UatDriveResults[0].Detail);
        Assert.Contains("1 thao tác chạy được", report.UatDriveResults[0].Detail);
        Assert.True(report.UatDriveResults[1].Pass, report.UatDriveResults[1].Detail);
        Assert.Contains("không kết luận", report.UatDriveResults[1].Detail);
    }

    // Trước đây chỉ 5 kịch bản đầu được lái — kịch bản 6–8 là chỗ cổng mù.
    [Fact]
    public async Task UatDrive_DrivesEveryScenarioOfTheSet()
    {
        var scenarios = Enumerable.Range(1, UatScenarioService.MaxScenarios)
            .Select(i => Plan($"Kịch bản {i}", ("Mở màn hình 'Danh sách'", [Do(UatActionKind.Open, "Danh sách")])))
            .ToArray();

        var report = await DriveAsync(PlanShell(), scenarios);
        if (!RanWhenConfigured(report))
            return;

        Assert.Equal(UatScenarioService.MaxScenarios, report.UatDriveResults.Count);
        Assert.All(report.UatDriveResults, x => Assert.True(x.Pass, x.Detail));
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _checker.DisposeAsync();
        try { Directory.Delete(_dir, true); } catch { }
    }
}
