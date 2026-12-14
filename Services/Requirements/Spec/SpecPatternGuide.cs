using System.Text.RegularExpressions;
using ICOGenerator.Services.Requirements.Ux;

namespace ICOGenerator.Services.Requirements.Spec;

/// <summary>
/// Chọn cách đặc tả riêng của từng dạng màn (<c>ai-design-spec-patterns.v1.md</c>) cho prompt sinh AI Design
/// Spec — CHỈ các dạng màn mà bản thiết kế UX của dự án thật sự có. Template chia mục theo heading
/// <c>## &lt;giá trị UxPattern&gt;</c>; dạng màn không có mục (list, detail, dashboard…) dùng luật chung của mục 6
/// trong system prompt.
///
/// <para>
/// Vì sao không để cả bảy đoạn cố định trong system prompt như trước: mỗi dự án chỉ dùng vài dạng màn, đoạn của
/// dạng vắng mặt chỉ tốn token và kéo model về những thứ không có (đoạn <c>library</c> còn mang ví dụ của một dự
/// án cũ). Không có bản thiết kế ⇒ null, cùng chỗ với khối bản thiết kế.
/// </para>
/// </summary>
public static partial class SpecPatternGuide
{
    public const string TemplatePath = "BusinessAnalyst/ai-design-spec-patterns.v1.md";

    /// <summary>Đoạn hướng dẫn của các dạng màn có trong bản thiết kế, theo thứ tự trong template; null khi không có gì.</summary>
    public static string? Select(string? template, string? blueprintJson)
    {
        var patterns = UxBlueprintBuilder.Parse(blueprintJson).Screens
            .Select(s => s.Pattern)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (patterns.Count == 0 || string.IsNullOrWhiteSpace(template))
            return null;

        var picked = Sections(template)
            .Where(section => patterns.Contains(section.Pattern))
            .Select(section => "- " + section.Body)
            .ToList();
        return picked.Count == 0 ? null : string.Join("\n", picked);
    }

    /// <summary>Các mục <c>## &lt;dạng màn&gt;</c> của template (đã cắt comment HTML), nội dung gộp thành một dòng.</summary>
    public static IReadOnlyList<(string Pattern, string Body)> Sections(string template)
    {
        var text = HtmlCommentRegex().Replace(template, string.Empty).Replace("\r\n", "\n");
        var result = new List<(string, string)>();
        foreach (Match match in SectionRegex().Matches(text))
        {
            var body = string.Join(" ", match.Groups["body"].Value
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            if (body.Length > 0)
                result.Add((match.Groups["pattern"].Value.Trim(), body));
        }
        return result;
    }

    [GeneratedRegex("<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex HtmlCommentRegex();

    [GeneratedRegex(@"^##[ \t]+(?<pattern>\S+)[ \t]*\n(?<body>.*?)(?=^##[ \t]|\z)", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex SectionRegex();
}
