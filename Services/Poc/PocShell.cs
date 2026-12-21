using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ICOGenerator.Services.Poc;

/// <summary>
/// Ghép VỎ POC (design system) từ mã nguồn có cấu trúc trong <c>Prompts/Design/poc-shell/</c> thành MỘT file
/// HTML tự chứa — đúng hình dạng mà phần còn lại của app vẫn dùng (marker <c>POC_CONTENT</c>/<c>POC_SCRIPT</c>,
/// một <c>&lt;style&gt;</c> và một <c>&lt;script&gt;</c> của shell).
///
/// <para>
/// Nguồn chia theo trách nhiệm để sửa một chỗ là đủ: <c>styles/tokens.css</c> giữ MỌI giá trị thiết kế
/// (màu, cỡ chữ, khoảng cách, bo góc, đổ bóng…), các file <c>styles/*.css</c> khác chỉ tham chiếu token;
/// <c>scripts/*.js</c> là các đoạn thân của MỘT hàm IIFE của shell (chung một phạm vi, nối theo thứ tự trong
/// <c>manifest.json</c>). Thư viện bên thứ ba nằm trong <c>vendor/</c> và được NHÚNG thẳng vào file (font
/// icon thành data URI) — POC mở được không cần mạng, không phụ thuộc CDN.
/// </para>
///
/// <para>
/// Ghép là hàm thuần, tất định: cùng nguồn ⇒ cùng kết quả từng byte. Nguồn hỏng (thiếu file, directive lạ
/// hoặc lặp, vendor trỏ ra ngoài) ném lỗi ngay thay vì sinh ra một vỏ thiếu mảnh — đó là lỗi đóng gói, không
/// phải tình huống runtime cần chịu đựng.
/// </para>
/// </summary>
public static class PocShell
{
    public const string ManifestFileName = "manifest.json";

    /// <summary>Tên meta mang phiên bản design system trong mọi POC sinh ra.</summary>
    public const string VersionMetaName = "poc-design-system";

    /// <summary>Thuộc tính đánh dấu khối thư viện nhúng (để gập khi agent đọc file, để test nhận diện).</summary>
    public const string VendorAttribute = "data-poc-vendor";

    private static readonly string[] Directives = ["version", "vendor-styles", "styles", "vendor-scripts", "scripts"];

    // Dòng directive: "<!-- @poc-shell NAME -->" hoặc "/* @poc-shell NAME */", đứng một mình trên dòng.
    private static readonly Regex DirectiveLine = new(
        @"^\s*(?:<!--|/\*)\s*@poc-shell\s+(?<name>[a-z-]+)\s*(?:-->|\*/)\s*$", RegexOptions.Compiled);

    // Một mục trong danh sách src của @font-face: url("…") kèm format("…") tùy chọn.
    private static readonly Regex FontSrcItem = new(
        @"url\(\s*(?<q>[""']?)(?<path>[^""')?#]+)(?<rest>[^""')]*)\k<q>\s*\)(?:\s*format\(\s*[""'][^""']*[""']\s*\))?",
        RegexOptions.Compiled);

    private static readonly Regex SourceMapComment = new(
        @"/\*#\s*sourceMappingURL=[^*]*\*/|//#\s*sourceMappingURL=\S*", RegexOptions.Compiled);

    /// <summary>Thư mục nguồn vỏ POC, tính từ ContentRootPath (cùng gốc "Prompts" với PromptTemplateService).</summary>
    public static string DirectoryPath(string contentRootPath) =>
        Path.Combine(contentRootPath, "Prompts", "Design", "poc-shell");

    /// <summary>Có nguồn vỏ POC ở <paramref name="shellDirectory"/> không (cài đặt thiếu thư mục ⇒ false).</summary>
    public static bool Exists(string shellDirectory) =>
        File.Exists(Path.Combine(shellDirectory, ManifestFileName));

    private static readonly JsonSerializerOptions ManifestJson = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Đọc manifest — thứ tự file trong đó CHÍNH LÀ thứ tự cascade CSS / thứ tự chạy JS.</summary>
    public static PocShellManifest ReadManifest(string shellDirectory)
    {
        var path = Path.Combine(shellDirectory, ManifestFileName);
        var manifest = JsonSerializer.Deserialize<PocShellManifest>(File.ReadAllText(path), ManifestJson);
        if (manifest == null || string.IsNullOrWhiteSpace(manifest.DesignSystemVersion) || string.IsNullOrWhiteSpace(manifest.Shell))
            throw new InvalidOperationException($"POC shell manifest '{path}' is missing designSystemVersion or shell.");
        return manifest;
    }

    /// <summary>Ghép vỏ POC hoàn chỉnh (một file HTML tự chứa) từ <paramref name="shellDirectory"/>.</summary>
    public static string Compose(string shellDirectory)
    {
        var manifest = ReadManifest(shellDirectory);
        var replacements = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["version"] = $"    <meta name=\"{VersionMetaName}\" content=\"{Encode(manifest.DesignSystemVersion)}\" />",
            ["vendor-styles"] = string.Join("\n", manifest.Vendor.Styles.Select(file =>
                $"    <style {VendorAttribute}=\"{Encode(Path.GetFileName(file))}\">\n" +
                InlineVendorCss(shellDirectory, ReadSource(shellDirectory, file), manifest.Vendor, file) +
                "\n    </style>")),
            ["styles"] = JoinSources(shellDirectory, manifest.Styles),
            ["vendor-scripts"] = string.Join("\n", manifest.Vendor.Scripts.Select(file =>
                $"    <script {VendorAttribute}=\"{Encode(Path.GetFileName(file))}\">\n" +
                VendorScript(ReadSource(shellDirectory, file), file) +
                "\n    </script>")),
            ["scripts"] = JoinSources(shellDirectory, manifest.Scripts)
        };

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var output = new StringBuilder();
        var lines = ReadSource(shellDirectory, manifest.Shell).Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var match = DirectiveLine.Match(lines[i]);
            if (match.Success)
            {
                var name = match.Groups["name"].Value;
                if (!replacements.TryGetValue(name, out var replacement))
                    throw new InvalidOperationException($"POC shell: unknown directive '@poc-shell {name}' in {manifest.Shell}.");
                if (!seen.Add(name))
                    throw new InvalidOperationException($"POC shell: directive '@poc-shell {name}' appears more than once.");
                output.Append(replacement);
            }
            else
            {
                output.Append(lines[i]);
            }
            if (i < lines.Length - 1)
                output.Append('\n');
        }

        var missing = Directives.Where(d => !seen.Contains(d)).ToList();
        if (missing.Count > 0)
            throw new InvalidOperationException($"POC shell: {manifest.Shell} lacks directive(s): {string.Join(", ", missing)}.");
        return output.ToString();
    }

    /// <summary>Tên app trên sidebar của trang gallery.</summary>
    public const string GalleryAppName = "POC Design System";

    /// <summary>Nhóm menu của các màn mẫu có sẵn trong vỏ (không khai <c>data-nav-group</c>).</summary>
    public const string GalleryPatternsGroup = "Patterns";

    private const string GalleryPatternsIcon = "collection";

    /// <summary>
    /// Trang GALLERY của design system: vỏ POC giữ nguyên các màn mẫu của nó (các pattern: danh sách, chi tiết,
    /// dashboard, wizard, lịch, thư viện…) rồi NỐI THÊM <c>gallery.html</c> — trang nền tảng (màu, chữ, khoảng
    /// cách) và trang thành phần (nút, form, phản hồi, hiển thị dữ liệu) với mọi trạng thái. Menu dựng lại từ
    /// chính các <c>.page-view</c> nên thêm một trang vào gallery là tự có mục menu. Dùng để người thiết kế/dev
    /// đối chiếu và để test bắt hồi quy giao diện.
    /// </summary>
    public static string ComposeGallery(string shellDirectory)
    {
        var manifest = ReadManifest(shellDirectory);
        if (string.IsNullOrWhiteSpace(manifest.Gallery))
            throw new InvalidOperationException("POC shell manifest has no gallery.");
        var shell = Compose(shellDirectory);
        var gallery = ReadSource(shellDirectory, manifest.Gallery);
        var html = PocTemplate.AppendContent(shell, gallery)
            ?? throw new InvalidOperationException("POC shell: POC_CONTENT markers not found.");
        html = PocTemplate.ReplaceNav(html, GalleryNav(PocTemplate.GetContentBody(html), ShellNavIcons(shell)));
        return PocTemplate.ReplaceAppName(html, GalleryAppName);
    }

    // <section class="page-view …" data-view="…" [data-nav-group="…"] [data-nav-icon="…"]>
    private static readonly Regex PageViewTag = new(
        @"<section\b(?<attrs>[^>]*\bclass=""[^""]*\bpage-view\b[^""]*""[^>]*)>", RegexOptions.Compiled);

    // Một mục menu của vỏ: <i class="bi bi-ICON" …></i> rồi <span class="nav-label">LABEL</span>.
    private static readonly Regex ShellNavEntry = new(
        @"<i class=""bi bi-(?<icon>[a-z0-9-]+)""[^>]*></i>\s*<span class=""nav-label"">(?<label>[^<]+)</span>", RegexOptions.Compiled);

    private static readonly Regex TagAttribute = new(
        @"(?<name>[a-z][a-z0-9-]*)=""(?<value>[^""]*)""", RegexOptions.Compiled);

    /// <summary>
    /// Menu của gallery: mỗi <c>.page-view</c> một mục, gom theo <c>data-nav-group</c> (màn mẫu của vỏ vào nhóm
    /// <see cref="GalleryPatternsGroup"/>), giữ thứ tự xuất hiện — nhóm đầu chứa màn đang mở nên mục active khớp.
    /// Icon: <c>data-nav-icon</c> của section, không có thì icon của mục cùng tên trong menu mẫu của vỏ;
    /// icon nhóm lấy từ <c>data-nav-group-icon</c> ở section đầu của nhóm.
    /// </summary>
    internal static List<PocNavItem> GalleryNav(string content, IReadOnlyDictionary<string, string>? fallbackIcons = null)
    {
        var groups = new List<PocNavItem>();
        foreach (Match tag in PageViewTag.Matches(content ?? string.Empty))
        {
            var attrs = TagAttribute.Matches(tag.Groups["attrs"].Value)
                .GroupBy(a => a.Groups["name"].Value)
                .ToDictionary(g => g.Key, g => System.Net.WebUtility.HtmlDecode(g.First().Groups["value"].Value));
            if (!attrs.TryGetValue("data-view", out var view) || string.IsNullOrWhiteSpace(view))
                continue;

            var groupName = attrs.TryGetValue("data-nav-group", out var g) && !string.IsNullOrWhiteSpace(g)
                ? g.Trim() : GalleryPatternsGroup;
            var group = groups.FirstOrDefault(x => x.Label == groupName);
            if (group == null)
            {
                group = new PocNavItem
                {
                    Label = groupName,
                    Icon = attrs.TryGetValue("data-nav-group-icon", out var gi) && !string.IsNullOrWhiteSpace(gi) ? gi.Trim()
                        : groupName == GalleryPatternsGroup ? GalleryPatternsIcon : null,
                    Children = [],
                };
                groups.Add(group);
            }
            var label = view.Trim();
            string? icon = attrs.TryGetValue("data-nav-icon", out var ni) && !string.IsNullOrWhiteSpace(ni) ? ni.Trim() : null;
            if (icon == null && fallbackIcons != null && fallbackIcons.TryGetValue(label, out var fi))
                icon = fi;
            group.Children!.Add(new PocNavItem { Label = label, Icon = icon });
        }
        return groups;
    }

    /// <summary>Nhãn → icon của các mục trong menu mẫu có sẵn trong vỏ (để màn mẫu giữ icon của nó trong gallery).</summary>
    internal static Dictionary<string, string> ShellNavIcons(string shellHtml)
    {
        var icons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in ShellNavEntry.Matches(shellHtml ?? string.Empty))
            icons.TryAdd(System.Net.WebUtility.HtmlDecode(m.Groups["label"].Value).Trim(), m.Groups["icon"].Value);
        return icons;
    }

    /// <summary>Phiên bản design system ghi trong một file POC; null khi file sinh từ vỏ cũ (chưa đóng dấu).</summary>
    public static string? VersionOf(string html)
    {
        var match = Regex.Match(html ?? string.Empty,
            $@"<meta\s+name=""{VersionMetaName}""\s+content=""(?<v>[^""]*)""", RegexOptions.IgnoreCase);
        return match.Success ? System.Net.WebUtility.HtmlDecode(match.Groups["v"].Value) : null;
    }

    private static string JoinSources(string shellDirectory, IReadOnlyList<string> files)
    {
        if (files.Count == 0)
            throw new InvalidOperationException("POC shell manifest lists no styles or scripts.");
        // Mỗi file nguồn kết thúc bằng một dòng mới; bỏ dòng mới cuối cùng để directive thay đúng một dòng.
        return string.Concat(files.Select(f => EnsureTrailingNewline(ReadSource(shellDirectory, f)))).TrimEnd('\n');
    }

    // Font của vendor CSS (url tương đối) thành data URI; mục nằm trong dropAssets bị bỏ khỏi danh sách src.
    // Url tương đối nào không khai báo trong manifest là lỗi: file nhúng không được tham chiếu ra ngoài.
    private static string InlineVendorCss(string shellDirectory, string css, PocShellVendor vendor, string file)
    {
        css = SourceMapComment.Replace(css, string.Empty).TrimEnd();
        var dropped = new HashSet<string>(vendor.DropAssets, StringComparer.Ordinal);

        css = Regex.Replace(css, @"src\s*:\s*(?<list>[^;}]+)", m =>
        {
            var items = SplitTopLevel(m.Groups["list"].Value)
                .Where(item => !(FontSrcItem.Match(item) is { Success: true } u && dropped.Contains(u.Groups["path"].Value)))
                .ToList();
            return "src:" + string.Join(",", items);
        });

        css = FontSrcItem.Replace(css, m =>
        {
            var path = m.Groups["path"].Value;
            if (path.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                return m.Value;
            if (!vendor.InlineAssets.TryGetValue(path, out var asset))
                throw new InvalidOperationException($"POC shell: {file} references '{path}', which manifest.vendor.inlineAssets does not map.");
            var bytes = File.ReadAllBytes(SourcePath(shellDirectory, asset));
            var mime = Path.GetExtension(asset).ToLowerInvariant() switch
            {
                ".woff2" => "font/woff2",
                ".woff" => "font/woff",
                ".svg" => "image/svg+xml",
                ".png" => "image/png",
                _ => throw new InvalidOperationException($"POC shell: unsupported inline asset type '{asset}'.")
            };
            var format = m.Value.Contains("format(", StringComparison.Ordinal) ? m.Value[m.Value.IndexOf("format(", StringComparison.Ordinal)..] : string.Empty;
            return $"url(\"data:{mime};base64,{Convert.ToBase64String(bytes)}\")" + (format.Length > 0 ? " " + format : string.Empty);
        });

        if (css.Contains("</style", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"POC shell: {file} contains '</style' and cannot be embedded.");
        return css;
    }

    private static string VendorScript(string js, string file)
    {
        js = SourceMapComment.Replace(js, string.Empty).TrimEnd();
        if (js.Contains("</script", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"POC shell: {file} contains '</script' and cannot be embedded.");
        return js;
    }

    // Tách "a, url(x), b" theo dấu phẩy ở mức ngoài cùng (dấu phẩy trong ngoặc/chuỗi không tách).
    private static IEnumerable<string> SplitTopLevel(string list)
    {
        var depth = 0;
        char? quote = null;
        var start = 0;
        for (var i = 0; i < list.Length; i++)
        {
            var c = list[i];
            if (quote != null) { if (c == quote) quote = null; continue; }
            if (c is '"' or '\'') quote = c;
            else if (c == '(') depth++;
            else if (c == ')') depth--;
            else if (c == ',' && depth == 0) { yield return list[start..i]; start = i + 1; }
        }
        yield return list[start..];
    }

    private static string ReadSource(string shellDirectory, string relativePath) =>
        File.ReadAllText(SourcePath(shellDirectory, relativePath)).Replace("\r\n", "\n");

    private static string SourcePath(string shellDirectory, string relativePath)
    {
        var root = Path.GetFullPath(shellDirectory);
        var full = Path.GetFullPath(Path.Combine(root, relativePath));
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidOperationException($"POC shell: '{relativePath}' points outside {shellDirectory}.");
        if (!File.Exists(full))
            throw new InvalidOperationException($"POC shell: missing source file '{relativePath}'.");
        return full;
    }

    private static string EnsureTrailingNewline(string s) => s.EndsWith('\n') ? s : s + "\n";

    private static string Encode(string s) => System.Net.WebUtility.HtmlEncode(s);
}

/// <summary>Nội dung <c>Prompts/Design/poc-shell/manifest.json</c>.</summary>
public sealed record PocShellManifest
{
    public string DesignSystemVersion { get; init; } = string.Empty;
    public string Shell { get; init; } = string.Empty;
    public string? Gallery { get; init; }
    public IReadOnlyList<string> Styles { get; init; } = [];
    public IReadOnlyList<string> Scripts { get; init; } = [];
    public PocShellVendor Vendor { get; init; } = new();
}

/// <summary>Thư viện bên thứ ba nhúng vào vỏ POC.</summary>
public sealed record PocShellVendor
{
    public IReadOnlyList<string> Styles { get; init; } = [];
    public IReadOnlyList<string> Scripts { get; init; } = [];

    /// <summary>Url tương đối trong vendor CSS → file trong <c>vendor/</c>, nhúng thành data URI.</summary>
    public IReadOnlyDictionary<string, string> InlineAssets { get; init; } = new Dictionary<string, string>();

    /// <summary>Url tương đối bỏ khỏi danh sách <c>src</c> của @font-face (định dạng dự phòng không cần).</summary>
    public IReadOnlyList<string> DropAssets { get; init; } = [];
}
