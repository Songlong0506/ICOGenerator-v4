using System.Text.RegularExpressions;

namespace ICOGenerator.Services.Poc.Spec;

/// <summary>
/// Khoá KHỐI của một ghi chú ghim trên bản demo dựng từ đặc tả màn hình. Annotator đặt
/// <c>[data-poc-block="khoá"]</c> ở đầu selector của mọi phần tử nằm trong một khối (xem
/// <c>wwwroot/js/poc-annotator.js</c>), và khoá là <c>{slug màn}-{id khối}</c> do <see cref="PocSpecRenderer"/> đặt
/// từ <c>poc-screens.json</c> — nên ghi chú chỉ ra đúng khối cần vá trong đặc tả, kể cả sau khi bản demo dựng lại.
/// </summary>
public static partial class PocBlockAnchor
{
    [GeneratedRegex("""\[data-poc-block="([a-z0-9-]+)"\]""")]
    private static partial Regex BlockPattern();

    /// <summary>Khoá khối trong selector của ghi chú; <c>null</c> khi ghi chú không nằm trong khối nào (bản demo HTML cũ).</summary>
    public static string? FromSelector(string? selector)
    {
        if (string.IsNullOrWhiteSpace(selector))
            return null;
        var match = BlockPattern().Match(selector);
        return match.Success ? match.Groups[1].Value : null;
    }
}
