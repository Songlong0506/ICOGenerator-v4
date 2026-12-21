using System.Text.RegularExpressions;
using ICOGenerator.Services.Poc;
using ICOGenerator.Services.Poc.Spec;
using Xunit;

namespace ICOGenerator.Tests.Artifacts;

/// <summary>
/// Bộ ghép vỏ POC (<see cref="PocShell"/>) và các luật giữ design system nhất quán lâu dài: ghép tất định, không
/// phụ thuộc mạng, đóng dấu phiên bản, mọi giá trị thiết kế đi qua token. Các luật "lint" chạy trên NGUỒN thật
/// trong <c>Prompts/Design/poc-shell/</c> — ai thêm CSS dùng mã màu thô là test đỏ ngay, không đợi review.
/// </summary>
public class PocShellTests : IDisposable
{
    private readonly string _scratch = Path.Combine(Path.GetTempPath(), "poc-shell-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_scratch))
            Directory.Delete(_scratch, recursive: true);
    }

    private static string Source(string relative) =>
        File.ReadAllText(Path.Combine(PocShellSource.Directory(), relative));

    private static IEnumerable<string> StyleFiles() =>
        Directory.GetFiles(Path.Combine(PocShellSource.Directory(), "styles"), "*.css").OrderBy(f => f, StringComparer.Ordinal);

    // ---------- Ghép ----------

    [Fact]
    public void Compose_IsDeterministic()
    {
        Assert.Equal(PocShellSource.Compose(), PocShellSource.Compose());
    }

    // Script của vỏ được nhúng vào MỘT thẻ <script> inline: "</script" đóng thẻ sớm, còn "<!--" (nhất là khi theo sau
    // có "<script") đẩy trình phân tích HTML vào trạng thái escaped và nuốt mất thẻ đóng thật ⇒ cả vỏ chết với
    // SyntaxError. Test Chromium tự bỏ qua khi máy không có trình duyệt nên luật này phải kiểm ngay trên nguồn.
    [Fact]
    public void ShellScripts_HaveNothingThatBreaksTheInlineScriptElement()
    {
        var offenders = Directory.GetFiles(Path.Combine(PocShellSource.Directory(), "scripts"), "*.js")
            .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (File: Path.GetFileName(f), Line: i + 1, Text: line)))
            .Where(l => l.Text.Contains("<!--", StringComparison.Ordinal)
                || l.Text.Contains("</script", StringComparison.OrdinalIgnoreCase))
            .Select(l => $"{l.File}:{l.Line}: {l.Text.Trim()}")
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void Compose_StampsTheDesignSystemVersion()
    {
        var manifest = PocShell.ReadManifest(PocShellSource.Directory());
        var html = PocShellSource.Compose();

        Assert.Matches(@"^\d+\.\d+\.\d+$", manifest.DesignSystemVersion);
        Assert.Equal(manifest.DesignSystemVersion, PocShell.VersionOf(html));
        Assert.Null(PocShell.VersionOf("<html><head></head></html>"));
    }

    [Fact]
    public void Compose_LoadsNothingFromTheNetwork()
    {
        var html = PocShellSource.Compose();

        Assert.DoesNotMatch(new Regex(@"<link\b[^>]*\bhref\s*=\s*[""']?(https?:)?//", RegexOptions.IgnoreCase), html);
        Assert.DoesNotMatch(new Regex(@"<script\b[^>]*\bsrc\s*=", RegexOptions.IgnoreCase), html);
        Assert.DoesNotMatch(new Regex(@"url\(\s*[""']?(https?:)?//", RegexOptions.IgnoreCase), html);
        Assert.DoesNotContain("sourceMappingURL", html);
        Assert.Contains("url(\"data:font/woff2;base64,", html);
    }

    [Fact]
    public void InlinedScripts_CannotSwallowTheNextScriptElement()
    {
        // Script vỏ được nhúng inline vào <script>. "</script" đóng thẻ sớm; "<!--" (kèm một "<script" phía sau)
        // đẩy parser HTML vào trạng thái double-escaped, "</script>" không còn đóng thẻ và script trang bị nuốt
        // ("Unexpected token '<'", mọi màn POC đứng im). Viết "<\/" và "<\!--" thay thế.
        var manifest = PocShell.ReadManifest(PocShellSource.Directory());

        foreach (var file in manifest.Scripts.Concat(manifest.Vendor.Scripts))
        {
            var js = Source(file);
            Assert.False(js.Contains("<!--", StringComparison.Ordinal), $"{file} chứa nguyên văn \"<!--\"");
            Assert.False(js.Contains("</script", StringComparison.OrdinalIgnoreCase), $"{file} chứa nguyên văn \"</script\"");
            // Browser Link/Hot Reload của Visual Studio chèn <script> trước "</body>" ĐẦU TIÊN của trang — nằm trong
            // chuỗi JS của vỏ là thẻ chèn rơi vào giữa script, cả vỏ chết khi chạy app từ VS.
            Assert.False(js.Contains("</body", StringComparison.OrdinalIgnoreCase), $"{file} chứa nguyên văn \"</body\"");
        }
    }

    [Fact]
    public void Compose_KeepsEveryMarkerExactlyOnce()
    {
        var html = PocShellSource.Compose();

        foreach (var marker in new[]
                 {
                     PocTemplate.StartMarker, PocTemplate.EndMarker,
                     PocTemplate.ScriptStartMarker, PocTemplate.ScriptEndMarker, PocTemplate.ScriptPlaceholder,
                 })
            Assert.Single(Regex.Matches(html, Regex.Escape(marker)));

        Assert.DoesNotContain("@poc-shell", html);
    }

    [Fact]
    public void Compose_EmbedsEachVendorFileOnce()
    {
        var manifest = PocShell.ReadManifest(PocShellSource.Directory());
        var html = PocShellSource.Compose();

        foreach (var file in manifest.Vendor.Styles.Concat(manifest.Vendor.Scripts))
            Assert.Single(Regex.Matches(html, $"{PocShell.VendorAttribute}=\"{Regex.Escape(Path.GetFileName(file))}\""));
    }

    // ---------- Nguồn ----------

    [Fact]
    public void Manifest_ListsEveryExistingSourceFile_AndNoFileIsOrphaned()
    {
        var dir = PocShellSource.Directory();
        var manifest = PocShell.ReadManifest(dir);
        var listed = manifest.Styles.Concat(manifest.Scripts)
            .Concat(manifest.Vendor.Styles).Concat(manifest.Vendor.Scripts).Concat(manifest.Vendor.InlineAssets.Values)
            .Append(manifest.Shell).Append(manifest.Gallery!)
            .Select(p => p.Replace('\\', '/'))
            .ToList();

        foreach (var file in listed)
            Assert.True(File.Exists(Path.Combine(dir, file)), $"manifest lists a missing file: {file}");

        Assert.Equal(listed.Count, listed.Distinct(StringComparer.Ordinal).Count());

        foreach (var folder in new[] { "styles", "scripts" })
        foreach (var file in Directory.GetFiles(Path.Combine(dir, folder)))
        {
            var relative = folder + "/" + Path.GetFileName(file);
            Assert.True(listed.Contains(relative), $"{relative} is not in manifest.json, so the shell never loads it");
        }
    }

    [Fact]
    public void Tokens_AreTheOnlyPlaceWithRawColours()
    {
        var offenders = StyleFiles()
            .Where(f => Path.GetFileName(f) != "tokens.css")
            .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (file: Path.GetFileName(f), line, no: i + 1)))
            .Where(x => PocStyleRules.RawColour.IsMatch(PocStyleRules.StripComments(x.line)))
            .Select(x => $"{x.file}:{x.no}: {x.line.Trim()}")
            .ToList();

        Assert.True(offenders.Count == 0, "Use a colour token from tokens.css instead of:\n" + string.Join("\n", offenders));
    }

    // Cùng danh sách thuộc tính với CSS riêng của khối widget (PocWidgetCode) — một luật, hai nơi kiểm.
    public static IEnumerable<object[]> TokenProperties() => PocStyleRules.TokenProperties.Select(p => new object[] { p });

    [Theory]
    [MemberData(nameof(TokenProperties))]
    public void Tokens_CarryEveryTypographyShapeAndLayerValue(string property)
    {
        // Giá trị phải đi qua var(--…); ngoại lệ hợp lệ: 0/none/inherit/unset (không phải một quyết định thiết kế).
        var offenders = new List<string>();
        foreach (var file in StyleFiles().Where(f => Path.GetFileName(f) != "tokens.css"))
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
                if (PocStyleRules.UntokenizedValues(PocStyleRules.StripComments(lines[i]), property).Any())
                    offenders.Add($"{Path.GetFileName(file)}:{i + 1}: {lines[i].Trim()}");
        }

        Assert.True(offenders.Count == 0, $"Use a token for {property}:\n" + string.Join("\n", offenders));
    }

    [Fact]
    public void EveryCustomPropertyUsed_IsDefined()
    {
        var dir = PocShellSource.Directory();
        var defined = new HashSet<string>(StringComparer.Ordinal);
        var definition = new Regex(@"(--[a-z0-9-]+)\s*:", RegexOptions.Compiled);
        var use = new Regex(@"var\(\s*(--[a-z0-9-]+)", RegexOptions.Compiled);

        var sources = StyleFiles()
            .Concat(Directory.GetFiles(Path.Combine(dir, "scripts"), "*.js"))
            .Append(Path.Combine(dir, "shell.html"))
            .Append(Path.Combine(dir, "gallery.html"))
            .ToList();
        foreach (var file in sources)
        foreach (Match m in definition.Matches(File.ReadAllText(file)))
            defined.Add(m.Groups[1].Value);

        var undefined = sources
            .SelectMany(f => use.Matches(File.ReadAllText(f)).Select(m => (file: Path.GetFileName(f), name: m.Groups[1].Value)))
            .Where(x => !defined.Contains(x.name) && !x.name.StartsWith("--bs-", StringComparison.Ordinal))
            .Select(x => $"{x.file}: {x.name}")
            .Distinct()
            .ToList();

        Assert.True(undefined.Count == 0, "Undefined custom properties:\n" + string.Join("\n", undefined));
    }

    // Mọi cặp chữ/nền mà shell dùng cho chữ thường phải đạt WCAG AA (≥ 4.5:1). Đổi một token màu làm tụt tương phản
    // là test đỏ ngay — chuẩn của bản demo giao cho dev, không đợi ai soi bằng mắt.
    [Theory]
    [InlineData("--color-text", "--color-bg")]
    [InlineData("--color-text-secondary", "--color-bg")]
    [InlineData("--color-text-muted", "--color-bg")]
    [InlineData("--color-text-muted", "--color-surface-sunken")]
    [InlineData("--color-text-subtle", "--color-bg")]
    [InlineData("--color-text-subtle", "--color-surface-sunken")]
    [InlineData("--color-text-subtle", "--color-surface-subtle")]
    [InlineData("--color-text-inverse", "--color-primary")]
    [InlineData("--color-text-inverse", "--color-primary-hover")]
    [InlineData("--color-text-inverse", "--color-danger")]
    [InlineData("--color-text-inverse", "--color-success")]
    [InlineData("--color-primary", "--color-bg")]
    [InlineData("--color-primary-fg", "--color-primary-bg")]
    [InlineData("--color-primary-fg", "--color-primary-bg-strong")]
    [InlineData("--color-success-fg", "--color-success-bg")]
    [InlineData("--color-warning-fg", "--color-warning-bg")]
    [InlineData("--color-danger-fg", "--color-danger-bg")]
    [InlineData("--color-info-fg", "--color-info-bg")]
    [InlineData("--color-neutral-fg", "--color-neutral-bg")]
    [InlineData("--color-text-inverse-muted", "--color-surface-inverse")]
    public void Tokens_TextPairsMeetWcagAa(string text, string background)
    {
        var tokens = TokenValues();
        var ratio = ContrastRatio(Hex(tokens, text), Hex(tokens, background));

        Assert.True(ratio >= 4.5, $"{text} on {background} is {ratio:0.00}:1 — WCAG AA needs 4.5:1 for body text.");
    }

    private static Dictionary<string, string> TokenValues()
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(Source("styles/tokens.css"), @"(--[a-z0-9-]+)\s*:\s*([^;]+);"))
            values.TryAdd(m.Groups[1].Value, m.Groups[2].Value.Trim());
        return values;
    }

    // Đi theo chuỗi var(--…) đến mã hex.
    private static string Hex(IReadOnlyDictionary<string, string> tokens, string name)
    {
        var value = tokens[name];
        for (var hop = 0; hop < 10; hop++)
        {
            var alias = Regex.Match(value, @"^var\((--[a-z0-9-]+)\)$");
            if (!alias.Success)
                break;
            value = tokens[alias.Groups[1].Value];
        }
        Assert.Matches("^#([0-9a-fA-F]{3}|[0-9a-fA-F]{6})$", value);
        return value;
    }

    private static double ContrastRatio(string a, string b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(string hex)
    {
        hex = hex.TrimStart('#');
        if (hex.Length == 3)
            hex = string.Concat(hex.Select(c => new string(c, 2)));
        double Channel(int i)
        {
            var c = Convert.ToInt32(hex.Substring(i * 2, 2), 16) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(0) + 0.7152 * Channel(1) + 0.0722 * Channel(2);
    }

    [Fact]
    public void Gallery_UsesTokensOnly()
    {
        var gallery = Source("gallery.html");

        Assert.DoesNotMatch(PocStyleRules.RawColour, gallery);
        Assert.DoesNotContain(PocTemplate.StartMarker, gallery);
    }

    // ---------- Gallery ----------

    [Fact]
    public void ComposeGallery_KeepsTheShellPatterns_AddsTheGalleryPages_AndBuildsTheMenuFromThem()
    {
        var html = PocShell.ComposeGallery(PocShellSource.Directory());
        var content = PocTemplate.GetContentBody(html);
        var views = Regex.Matches(content, @"class=""page-view[^""]*""\s+data-view=""(?<v>[^""]+)""")
            .Select(m => m.Groups["v"].Value)
            .ToList();
        var nav = PocShell.GalleryNav(content);

        Assert.Contains("Overview", views);
        Assert.Contains("Colors", views);
        Assert.Contains("Forms", views);
        Assert.Equal(views, nav.SelectMany(g => g.Children!).Select(c => c.Label).ToList());
        Assert.Equal(PocShell.GalleryPatternsGroup, nav[0].Label);
        Assert.Contains(nav, g => g.Label == "Foundations");
        Assert.Contains(nav, g => g.Label == "Components");
        Assert.Contains($"<span class=\"app-name\">{PocShell.GalleryAppName}</span>", html);
        Assert.Single(Regex.Matches(html, @"class=""page-view active"""));
        Assert.Contains("<span class=\"nav-label\">Colors</span>", html);
    }

    [Fact]
    public void GalleryNav_UsesSectionIcons_FallsBackToTheShellMenu()
    {
        const string content = """
            <section class="page-view active" data-view="Overview"></section>
            <section class="page-view" data-view="Colors" data-nav-group="Foundations" data-nav-group-icon="palette" data-nav-icon="droplet"></section>
            <section class="page-view" data-view="Type &amp; Size" data-nav-group="Foundations"></section>
            <div class="page-view-like" data-view="Ignored"></div>
            """;

        var nav = PocShell.GalleryNav(content, new Dictionary<string, string> { ["Overview"] = "grid" });

        Assert.Equal(["Patterns", "Foundations"], nav.Select(g => g.Label));
        Assert.Equal("grid", nav[0].Children![0].Icon);
        Assert.Equal("palette", nav[1].Icon);
        Assert.Equal(["Colors", "Type & Size"], nav[1].Children!.Select(c => c.Label));
        Assert.Equal("droplet", nav[1].Children![0].Icon);
        Assert.Null(nav[1].Children![1].Icon);
    }

    [Fact]
    public void ShellNavIcons_ReadsTheTemplateMenu()
    {
        var icons = PocShell.ShellNavIcons(PocShellSource.Compose());

        Assert.Equal("grid", icons["Overview"]);
        Assert.Equal("inbox", icons["Approval Queue"]);
    }

    // ---------- Nguồn hỏng phải ném lỗi ----------

    private string MiniShell(string shellHtml, string? extraManifest = null)
    {
        Directory.CreateDirectory(Path.Combine(_scratch, "styles"));
        Directory.CreateDirectory(Path.Combine(_scratch, "scripts"));
        File.WriteAllText(Path.Combine(_scratch, "styles", "a.css"), ".a { color: var(--x); }");
        File.WriteAllText(Path.Combine(_scratch, "scripts", "a.js"), "var a = 1;");
        File.WriteAllText(Path.Combine(_scratch, "shell.html"), shellHtml);
        File.WriteAllText(Path.Combine(_scratch, PocShell.ManifestFileName), $$"""
            {
              "designSystemVersion": "9.9.9",
              "shell": "shell.html",
              "styles": ["styles/a.css"],
              "scripts": ["scripts/a.js"],
              "vendor": { "styles": [], "scripts": [], "inlineAssets": {}, "dropAssets": [] }{{extraManifest}}
            }
            """);
        return _scratch;
    }

    private const string ValidShell = """
        <html><head>
            <!-- @poc-shell version -->
            <!-- @poc-shell vendor-styles -->
            <style>
            /* @poc-shell styles */
            </style>
        </head><body>
            <!-- @poc-shell vendor-scripts -->
            <script>
            /* @poc-shell scripts */
            </script>
        </body></html>
        """;

    [Fact]
    public void Compose_MinimalSource_InlinesStylesScriptsAndVersion()
    {
        var html = PocShell.Compose(MiniShell(ValidShell));

        Assert.Contains(".a { color: var(--x); }", html);
        Assert.Contains("var a = 1;", html);
        Assert.Equal("9.9.9", PocShell.VersionOf(html));
    }

    [Theory]
    [InlineData("<!-- @poc-shell unknown -->")]
    [InlineData("<!-- @poc-shell styles -->")]
    public void Compose_RejectsUnknownOrDuplicatedDirectives(string extraLine)
    {
        var dir = MiniShell(ValidShell.Replace("</body>", extraLine + "\n</body>"));

        Assert.Throws<InvalidOperationException>(() => PocShell.Compose(dir));
    }

    [Fact]
    public void Compose_RejectsAMissingDirective()
    {
        var dir = MiniShell(ValidShell.Replace("/* @poc-shell scripts */", string.Empty));

        var error = Assert.Throws<InvalidOperationException>(() => PocShell.Compose(dir));
        Assert.Contains("scripts", error.Message);
    }

    [Fact]
    public void Compose_RejectsASourcePathOutsideTheShellFolder()
    {
        var dir = MiniShell(ValidShell);
        var manifest = File.ReadAllText(Path.Combine(dir, PocShell.ManifestFileName))
            .Replace("\"styles/a.css\"", "\"../outside.css\"");
        File.WriteAllText(Path.Combine(dir, PocShell.ManifestFileName), manifest);

        Assert.ThrowsAny<Exception>(() => PocShell.Compose(dir));
    }

    [Fact]
    public void ComposeGallery_WithoutAGallery_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => PocShell.ComposeGallery(MiniShell(ValidShell)));
    }
}
