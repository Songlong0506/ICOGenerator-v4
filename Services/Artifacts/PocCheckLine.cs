namespace ICOGenerator.Services.Artifacts;

/// <summary>
/// Khuôn MỘT dòng kết quả của tầng tự kiểm POC: <c>"PASS &lt;tên&gt; — chi tiết"</c> / <c>"FAIL &lt;tên&gt; — chi tiết"</c>
/// — dùng chung cho self-test rule (<c>pocSelfTest</c>), luồng end-to-end (<c>pocScenarios</c>) và lượt lái UAT.
///
/// <para>
/// <c>PlaywrightPocRuntimeChecker</c> dựng dòng; so hồi quy (<see cref="PocVerification"/>), ghép kịch bản UAT
/// (<see cref="PocUatCoverage"/>), báo cáo cho agent, trang POC Review và bảng so biến thể đọc lại. Trước đây mỗi
/// nơi tự cắt chuỗi (<c>StartsWith("PASS")</c>, <c>[4..]</c>, <c>[5..]</c>, tách ở " — ") — đổi khuôn ở chỗ dựng
/// là các nơi đọc lệch nhau mà không lỗi build nào báo. Dòng được LƯU nguyên văn trong lịch sử kiểm
/// (<c>PocVerification</c>), nên khuôn này không được đổi.
/// </para>
/// </summary>
public static class PocCheckLine
{
    public const string Pass = "PASS";
    public const string Fail = "FAIL";

    /// <summary>Ranh giới giữa tên mục kiểm và phần chi tiết.</summary>
    public const string DetailSeparator = " — ";

    public static string Format(bool pass, string name, string? detail)
        => $"{(pass ? Pass : Fail)} {name}{(string.IsNullOrEmpty(detail) ? string.Empty : DetailSeparator + detail)}";

    public static bool IsPass(string? line) => Trimmed(line).StartsWith(Pass, StringComparison.Ordinal);

    public static bool IsFail(string? line) => Trimmed(line).StartsWith(Fail, StringComparison.Ordinal);

    /// <summary>Phần sau chữ PASS/FAIL: <c>"&lt;tên&gt; — chi tiết"</c>.</summary>
    public static string Body(string? line)
    {
        var text = Trimmed(line);
        return IsPass(text) || IsFail(text) ? text[Pass.Length..].Trim() : text;
    }

    /// <summary>Tên mục kiểm (rule / kịch bản), không kèm chi tiết.</summary>
    public static string Name(string? line)
    {
        var body = Body(line);
        var dash = body.IndexOf(DetailSeparator, StringComparison.Ordinal);
        return (dash >= 0 ? body[..dash] : body).Trim();
    }

    private static string Trimmed(string? line) => (line ?? string.Empty).Trim();
}
