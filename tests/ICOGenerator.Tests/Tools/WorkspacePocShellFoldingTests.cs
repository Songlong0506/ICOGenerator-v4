using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Poc;
using ICOGenerator.Services.Tools;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace ICOGenerator.Tests.Tools;

/// <summary>
/// <c>ReadFile</c>/<c>SearchInFiles</c> trên <c>poc-demo.html</c> gập CSS + script của shell (~165 KB mà agent
/// không được sửa). Ở vòng sửa POC (UAT-fix, revision) agent tìm "modal"/"pocNavigate" và nhận về hàng chục
/// dòng shell chiếm hết trần kết quả, hoặc đọc từ đầu file và lội qua ~2.300 dòng CSS mới tới nội dung.
/// Các test dựng POC từ CHÍNH template thật nên chúng gãy khi bố cục template đổi làm mất mốc nhận diện.
/// </summary>
public class WorkspacePocShellFoldingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ico-pocfold-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }

    private WorkspaceTools NewTools(out string workspacePath)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["AgentWorkspace:RootPath"] = _root })
            .Build();
        var tools = new WorkspaceTools(config, new WorkspacePathResolver(config));
        tools.SetWorkspace("proj");
        workspacePath = tools.CurrentWorkspacePath;
        return tools;
    }

    private static string ShellDirectory() => ICOGenerator.Tests.Artifacts.PocShellSource.Directory();

    // Một POC "đã dựng": template thật + nội dung + script do model viết.
    private async Task<string> SeedDemoAsync(string workspace)
    {
        var implDir = Path.Combine(workspace, "04_Implementation");
        Assert.True(await PocDemoSeeder.SeedAsync(ShellDirectory(), implDir));
        var demoPath = Path.Combine(implDir, "poc-demo.html");
        var html = File.ReadAllText(demoPath);
        html = PocTemplate.ReplaceContent(html,
            "<section class=\"page-view active\" data-view=\"Orders\"><button class=\"btn btn-primary\" " +
            "data-bs-toggle=\"modal\" data-bs-target=\"#orderModal\">Add Order</button></section>")!;
        html = PocTemplate.ReplaceScript(html, "function approveOrder(id) { pocNavigate('Orders'); }")!;
        File.WriteAllText(demoPath, html);
        return html;
    }

    [Fact]
    public async Task ShellLineRanges_FindsTheTemplateStyleAndShellScript_NotThePageScript()
    {
        var html = await SeedDemoAsync(Path.Combine(_root, "direct"));
        var lines = html.Split('\n');

        var blocks = PocTemplate.ShellLineRanges(html);

        // Hai thư viện nhúng (Bootstrap, Bootstrap Icons) + CSS design system; rồi Bootstrap JS + script shell.
        Assert.Equal(
            ["embedded bootstrap-5.3.3.min.css", "embedded bootstrap-icons-1.13.2.min.css", "shell <style>",
             "embedded bootstrap-5.3.3.bundle.min.js", "shell <script>"],
            blocks.Select(b => b.What));
        foreach (var style in blocks.Take(3))
        {
            Assert.StartsWith("<style", lines[style.StartLine - 1].Trim());
            Assert.StartsWith("</style>", lines[style.EndLine - 1].Trim());
        }
        Assert.Equal("<script>", lines[blocks[4].StartLine - 1].Trim());
        // Script nghiệp vụ của model nằm SAU khối shell và không bị gập.
        var pageScriptLine = Array.FindIndex(lines, l => l.Contains("function approveOrder")) + 1;
        Assert.True(pageScriptLine > blocks[4].EndLine);
        // Gập được phần lớn file: đó là toàn bộ lý do tồn tại của cơ chế.
        var folded = blocks.Sum(b => b.EndLine - b.StartLine + 1);
        Assert.True(folded > lines.Length * 3 / 4, $"chỉ gập {folded}/{lines.Length} dòng");
    }

    [Fact]
    public void ShellLineRanges_FoldsAPocSeededFromTheOldCdnShell()
    {
        // Bản demo dựng trước khi vỏ nhúng Bootstrap: một <style>, Bootstrap JS từ CDN, rồi script shell.
        var html = string.Join("\n",
            "<html><head>",
            "    <link rel=\"stylesheet\" href=\"https://cdn.example/bootstrap.min.css\" />",
            "    <style>", "        .a { color: red; }", "    </style>",
            "</head><body>",
            PocTemplate.StartMarker, "<section class=\"page-view\" data-view=\"A\"></section>", PocTemplate.EndMarker,
            "    <script src=\"https://cdn.example/bootstrap.bundle.min.js\"></script>",
            "    <script>", "    (function () { })();", "    </script>",
            PocTemplate.ScriptStartMarker, "    <script>", "    /* POC_SCRIPT */", "    </script>", PocTemplate.ScriptEndMarker,
            "</body></html>");

        var blocks = PocTemplate.ShellLineRanges(html);

        Assert.Equal(["shell <style>", "shell <script src>", "shell <script>"], blocks.Select(b => b.What));
        Assert.Equal((3, 5), (blocks[0].StartLine, blocks[0].EndLine));
        Assert.Equal((11, 13), (blocks[2].StartLine, blocks[2].EndLine));
    }

    [Fact]
    public void ShellLineRanges_IsEmpty_ForNonPocHtml()
    {
        Assert.Empty(PocTemplate.ShellLineRanges("<html><head><style>a{}</style></head><body><script>x()</script></body></html>"));
    }

    [Fact]
    public async Task ReadFile_FoldsShell_KeepsMenuContentAndScript_WithRealLineNumbers()
    {
        var tools = NewTools(out var workspace);
        var html = await SeedDemoAsync(workspace);

        var result = await tools.ReadFile("04_Implementation/poc-demo.html");
        // Đọc hết các trang để chắc không trang nào lộ shell.
        var all = result;
        var guard = 0;
        while (all.Contains("[truncated: use offset=") && guard++ < 20)
        {
            var marker = "use offset=";
            var start = all.LastIndexOf(marker, StringComparison.Ordinal) + marker.Length;
            var offset = int.Parse(new string(all[start..].TakeWhile(char.IsDigit).ToArray()));
            all = all[..all.LastIndexOf("\n...[truncated", StringComparison.Ordinal)] + "\n" + await tools.ReadFile("04_Implementation/poc-demo.html", offset);
        }

        Assert.Contains("shell <style>", all);
        Assert.Contains("shell <script>", all);
        Assert.DoesNotContain("--bosch-blue", all);
        Assert.Contains("Add Order", all);
        Assert.Contains("function approveOrder", all);
        Assert.Contains("sidebar", all); // menu/sidebar vẫn đọc được để revision đổi menu
        Assert.True(all.Length < html.Length / 3, $"đọc ra {all.Length} ký tự trên file {html.Length}");

        // Số dòng là số dòng THẬT của file.
        var lines = html.Split('\n');
        var addLine = Array.FindIndex(lines, l => l.Contains("Add Order")) + 1;
        Assert.Contains($"{addLine}: ", all);
    }

    [Fact]
    public async Task SearchInFiles_SkipsShellMatches_AndReportsHowMany()
    {
        var tools = NewTools(out var workspace);
        await SeedDemoAsync(workspace);

        var result = tools.SearchInFiles("pocNavigate", "04_Implementation/poc-demo.html", maxResults: 200);

        Assert.Contains("function approveOrder", result);
        var hits = result.Split('\n').Count(l => l.Contains("poc-demo.html:"));
        Assert.Equal(1, hits);
        Assert.Contains("read-only shell CSS/script were left out", result);
    }

    [Fact]
    public async Task SearchInFiles_OnlyShellMatches_SaysSoInsteadOfPlainNoMatch()
    {
        var tools = NewTools(out var workspace);
        await SeedDemoAsync(workspace);

        var result = tools.SearchInFiles("--bosch-blue-hover", "04_Implementation/poc-demo.html");

        Assert.StartsWith("No match for '--bosch-blue-hover' outside the POC shell.", result);
    }

    [Fact]
    public async Task SeedAsync_WritesOnlyTheDemo_NotATemplateCopy()
    {
        var implDir = Path.Combine(_root, "seed", "04_Implementation");

        Assert.True(await PocDemoSeeder.SeedAsync(ShellDirectory(), implDir));

        Assert.Equal(["poc-demo.html"], Directory.GetFiles(implDir).Select(Path.GetFileName));
    }

    [Fact]
    public void Template_HasNoDeveloperGuideCommentBeforeHtml()
    {
        // Không model nào đọc comment trong template (lượt dựng không có ReadFile), còn trình duyệt thì có thể
        // lộ nó thành chữ khi comment bị xô lệch. Luật POC sống ở prompt + mô tả tool.
        var template = ICOGenerator.Tests.Artifacts.PocShellSource.Compose();
        Assert.StartsWith("<!DOCTYPE html>\n<html", template);
    }
}
