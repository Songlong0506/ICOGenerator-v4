using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ICOGenerator.Services.Poc.Handoff;

/// <summary>Một design token của vỏ POC: tên biến CSS, giá trị như viết, giá trị đã giải hết <c>var()</c>, nhóm.</summary>
public sealed record PocDesignToken(string Name, string Value, string Resolved, string Group);

/// <summary>
/// Xuất DESIGN TOKEN của vỏ POC (<c>styles/tokens.css</c> — nơi DUY NHẤT được viết giá trị thiết kế thô) cho dự án
/// thật: CSS custom properties nguyên bản, biến SCSS đã giải giá trị và JSON cho công cụ. Đọc thẳng từ file nguồn
/// của vỏ, nên ứng dụng thật và bản demo dùng chung một bảng màu/cỡ chữ/bo góc — dev không phải dò màu từ ảnh.
/// </summary>
public static partial class PocDesignTokens
{
    // Một khai báo "--tên: giá trị;" hoặc một chú thích (chú thích dạng "---- Tiêu đề ----" mở một nhóm mới).
    [GeneratedRegex(@"/\*(?<comment>.*?)\*/|(?<name>--[a-zA-Z0-9-]+)\s*:\s*(?<value>[^;{}]+);", RegexOptions.Singleline)]
    private static partial Regex Declaration();

    [GeneratedRegex(@"var\(\s*(?<name>--[a-zA-Z0-9-]+)\s*(?:,\s*(?<fallback>[^()]*(?:\([^()]*\)[^()]*)*))?\)")]
    private static partial Regex VarReference();

    [GeneratedRegex(@"^\s*-{2,}\s*(?<title>[^\r\n]+?)\s*-{2,}")]
    private static partial Regex GroupComment();

    /// <summary>Các token trong khối <c>:root</c> đầu tiên của <paramref name="tokensCss"/>, theo thứ tự khai báo.</summary>
    public static IReadOnlyList<PocDesignToken> Parse(string tokensCss)
    {
        var root = RootBlock(tokensCss);
        var raw = new List<(string Name, string Value, string Group)>();
        var group = "Tokens";
        foreach (Match match in Declaration().Matches(root))
        {
            if (match.Groups["comment"].Success)
            {
                var title = GroupComment().Match(match.Groups["comment"].Value);
                if (title.Success)
                    group = title.Groups["title"].Value.Trim();
                continue;
            }
            var value = Regex.Replace(match.Groups["value"].Value.Trim(), @"\s+", " ");
            raw.Add((match.Groups["name"].Value, value, group));
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var token in raw)
            values[token.Name] = token.Value;
        return raw.Select(t => new PocDesignToken(t.Name, t.Value, Resolve(t.Value, values, 0), t.Group)).ToList();
    }

    // Giải var(--x) bằng giá trị của --x (đệ quy, có giới hạn độ sâu chống vòng). Biến không có trong bảng thì
    // dùng giá trị dự phòng của var() nếu có, không thì giữ nguyên var() — SCSS vẫn biên dịch được.
    private static string Resolve(string value, IReadOnlyDictionary<string, string> values, int depth)
    {
        if (depth > 12 || !value.Contains("var(", StringComparison.Ordinal))
            return value;
        var resolved = VarReference().Replace(value, m =>
        {
            var name = m.Groups["name"].Value;
            if (values.TryGetValue(name, out var inner))
                return Resolve(inner, values, depth + 1);
            return m.Groups["fallback"].Success && m.Groups["fallback"].Value.Trim().Length > 0
                ? Resolve(m.Groups["fallback"].Value.Trim(), values, depth + 1)
                : m.Value;
        });
        return resolved;
    }

    private static string RootBlock(string css)
    {
        var start = css.IndexOf(":root", StringComparison.Ordinal);
        if (start < 0)
            return string.Empty;
        var open = css.IndexOf('{', start);
        if (open < 0)
            return string.Empty;
        var depth = 0;
        for (var i = open; i < css.Length; i++)
        {
            if (css[i] == '{') depth++;
            else if (css[i] == '}' && --depth == 0)
                return css.Substring(open + 1, i - open - 1);
        }
        return css[(open + 1)..];
    }

    /// <summary>
    /// File SCSS: mỗi token một biến <c>$tên</c> mang giá trị ĐÃ GIẢI (dùng được trong hàm SCSS như <c>rgba()</c>,
    /// <c>darken()</c>), cùng một map <c>$poc-tokens</c> để lặp. Bỏ lớp cầu nối Bootstrap (<c>--bs-*</c>): đó là
    /// chi tiết của vỏ POC, ứng dụng thật nối thư viện UI của nó vào các token ngữ nghĩa.
    /// </summary>
    public static string ToScss(IReadOnlyList<PocDesignToken> tokens, string designSystemVersion)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// Design tokens of the POC design system v" + designSystemVersion + " — generated from styles/tokens.css.");
        sb.AppendLine("// Values are resolved (no CSS variables), so SCSS functions can use them. Do not edit by hand:");
        sb.AppendLine("// change the design system and export again. The CSS custom properties are in design-tokens.css.");
        var group = string.Empty;
        foreach (var token in Exported(tokens))
        {
            if (token.Group != group)
            {
                group = token.Group;
                sb.AppendLine().Append("// ").AppendLine(group);
            }
            sb.Append('$').Append(token.Name[2..]).Append(": ").Append(token.Resolved).AppendLine(";");
        }
        sb.AppendLine().AppendLine("$poc-tokens: (");
        var list = Exported(tokens).ToList();
        for (var i = 0; i < list.Count; i++)
            sb.Append("  \"").Append(list[i].Name[2..]).Append("\": $").Append(list[i].Name[2..]).AppendLine(i < list.Count - 1 ? "," : string.Empty);
        sb.AppendLine(");");
        return sb.ToString();
    }

    /// <summary>File CSS: khai báo <c>:root</c> nguyên văn (giữ tham chiếu giữa các lớp token), bỏ cầu nối Bootstrap.</summary>
    public static string ToCss(IReadOnlyList<PocDesignToken> tokens, string designSystemVersion)
    {
        var sb = new StringBuilder();
        sb.AppendLine("/* Design tokens of the POC design system v" + designSystemVersion + " — generated from styles/tokens.css.");
        sb.AppendLine("   Load this file once at the root of the app; components reference the semantic tokens. */");
        sb.AppendLine(":root {");
        var group = string.Empty;
        foreach (var token in Exported(tokens))
        {
            if (token.Group != group)
            {
                group = token.Group;
                sb.Append("  /* ").Append(group).AppendLine(" */");
            }
            sb.Append("  ").Append(token.Name).Append(": ").Append(token.Value).AppendLine(";");
        }
        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>File JSON cho công cụ (Style Dictionary, Figma Tokens…): tên, giá trị, giá trị đã giải, nhóm.</summary>
    public static string ToJson(IReadOnlyList<PocDesignToken> tokens, string designSystemVersion) =>
        JsonSerializer.Serialize(new
        {
            designSystemVersion,
            source = "styles/tokens.css",
            tokens = Exported(tokens).Select(t => new { name = t.Name, value = t.Value, resolved = t.Resolved, group = t.Group })
        }, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    private static IEnumerable<PocDesignToken> Exported(IEnumerable<PocDesignToken> tokens) =>
        tokens.Where(t => !t.Name.StartsWith("--bs-", StringComparison.Ordinal));

    /// <summary>Số token xuất ra (không tính cầu nối Bootstrap) — cho README và báo cáo.</summary>
    public static int ExportedCount(IReadOnlyList<PocDesignToken> tokens) =>
        Exported(tokens).Count();
}
