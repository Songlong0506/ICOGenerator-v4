using System.Text.RegularExpressions;

namespace ICOGenerator.Services.Poc.Spec;

/// <summary>
/// Luật CSS của hệ thiết kế POC, một chỗ cho mọi nơi kiểm: CSS của shell (test <c>PocShellTests</c>) và CSS riêng của
/// khối widget (<see cref="PocWidgetCode"/>). Màu chỉ đến từ token; cỡ chữ, độ đậm, bo góc, giãn dòng, lớp, bóng và
/// chuyển động chỉ đi qua <c>var(--…)</c> — để một widget tự viết vẫn trông như phần còn lại của sản phẩm.
/// </summary>
public static class PocStyleRules
{
    /// <summary>Màu viết thô: mã hex hoặc hàm <c>rgb()/rgba()/hsl()/hsla()</c>.</summary>
    public static readonly Regex RawColour = new(@"#[0-9a-fA-F]{3,8}\b|\b(?:rgba?|hsla?)\(", RegexOptions.Compiled);

    /// <summary>Thuộc tính mà giá trị phải đi qua token (<c>var(--…)</c>).</summary>
    public static readonly IReadOnlyList<string> TokenProperties =
        new[] { "font-size", "font-weight", "border-radius", "line-height", "z-index", "box-shadow", "transition" };

    /// <summary>Giá trị không phải một quyết định thiết kế — được viết thẳng.</summary>
    public static bool IsNeutral(string value) => value is "0" or "none" or "inherit" or "unset";

    /// <summary>Bỏ chú thích <c>/* … */</c> (kể cả chú thích nhiều dòng).</summary>
    public static string StripComments(string css) => Regex.Replace(css, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    /// <summary>Các khai báo <paramref name="property"/> trong CSS (đã bỏ chú thích) có giá trị không qua token.</summary>
    public static IEnumerable<string> UntokenizedValues(string css, string property)
    {
        // Regex.Matches tĩnh dùng bộ nhớ đệm regex của .NET (mỗi thuộc tính một mẫu, ≤ 15) thay vì dựng —
        // và phân tích — lại mẫu ở mỗi lần audit.
        foreach (Match m in Regex.Matches(css, $@"(?<![\w-]){Regex.Escape(property)}\s*:\s*(?<value>[^;}}]+)"))
        {
            var value = m.Groups["value"].Value.Trim().Replace("!important", string.Empty).Trim();
            if (!IsNeutral(value) && !value.Contains("var(--", StringComparison.Ordinal))
                yield return value;
        }
    }
}
