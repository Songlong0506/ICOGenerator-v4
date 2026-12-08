using System.Text.RegularExpressions;
using Xunit;

namespace ICOGenerator.Tests.Shared;

// Trên server app chạy dưới virtual directory của IIS (vd. https://host/hcp-idea-app/). Một URL nội bộ viết
// cứng kiểu "/Notifications/Feed" bỏ mất tiền tố đó ⇒ 404 trên server, nhưng ở local (app ở "/") vẫn chạy
// bình thường — nên lỗi chỉ lộ sau khi deploy. Test này bắt nó lúc build:
//  - JS: mọi URL nội bộ phải đi qua appUrl() (site.js);
//  - View: href/src/action dùng "~/" hoặc Url.Action, không viết "/Controller/..." trần.
public class PathBaseUrlTests
{
    // Một literal chuỗi ('…', "…", `…`) mở đầu bằng "/Controller/" mà KHÔNG nằm ngay trong appUrl(.
    private static readonly Regex RawJsUrl = new(@"(?<!appUrl\()[""'`]/[A-Z][A-Za-z]+/", RegexOptions.Compiled);

    // Ghép thẳng origin với đường dẫn ("${location.origin}/x", location.origin + "/x") — bỏ mất base path,
    // bất kể tên route viết hoa hay thường (vd. route "poc-share").
    private static readonly Regex OriginPlusPath = new(@"location\.origin\s*(\}|\+\s*[""'`])/", RegexOptions.Compiled);

    // Thuộc tính HTML trỏ thẳng "/Controller/…" (thiếu "~").
    private static readonly Regex RawViewAttr = new(@"\b(href|src|action|formaction)=""/[A-Z][A-Za-z]+/", RegexOptions.Compiled);

    [Fact]
    public void Js_InternalUrls_GoThroughAppUrl()
    {
        var root = RepoRoot();
        var offenders = Directory.EnumerateFiles(Path.Combine(root, "wwwroot", "js"), "*.js", SearchOption.AllDirectories)
            .Where(f => !f.Replace('\\', '/').Contains("/lib/"))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (f, i, line)))
            .Where(x => !x.line.TrimStart().StartsWith("//") && (RawJsUrl.IsMatch(x.line) || OriginPlusPath.IsMatch(x.line)))
            .Select(x => $"{Path.GetRelativePath(root, x.f)}:{x.i + 1}: {x.line.Trim()}")
            .ToList();

        Assert.True(offenders.Count == 0,
            "URL nội bộ viết cứng (sẽ 404 khi app chạy dưới virtual directory) — bọc bằng appUrl(...):\n" +
            string.Join("\n", offenders));
    }

    [Fact]
    public void Views_InternalUrls_ArePathBaseAware()
    {
        var root = RepoRoot();
        var offenders = Directory.EnumerateFiles(Path.Combine(root, "Views"), "*.cshtml", SearchOption.AllDirectories)
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (f, i, line)))
            .Where(x => RawViewAttr.IsMatch(x.line) || RawJsUrl.IsMatch(x.line))
            .Select(x => $"{Path.GetRelativePath(root, x.f)}:{x.i + 1}: {x.line.Trim()}")
            .ToList();

        Assert.True(offenders.Count == 0,
            "URL nội bộ viết cứng trong View — dùng \"~/...\", Url.Action hoặc appUrl(...):\n" +
            string.Join("\n", offenders));
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ICOGenerator.csproj")))
                return dir.FullName;
        }

        throw new DirectoryNotFoundException("Không tìm thấy thư mục gốc của repo từ " + AppContext.BaseDirectory);
    }
}
