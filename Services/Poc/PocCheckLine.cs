using System.Text.RegularExpressions;

namespace ICOGenerator.Services.Poc;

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

    /// <summary>
    /// Rule KHÔNG được thể hiện trong bản demo (không có màn, nút chưa thiết kế, giới hạn khai sẵn). Không đỏ — demo
    /// không hỏng — nhưng cũng không được tính là đã kiểm: trước đây agent ghi PASS kèm "no screen in demo", và người
    /// duyệt đọc "58/58 PASS" như thể mọi rule đã chạy thật.
    /// </summary>
    public const string Skip = "SKIP";

    // Lời thú nhận ngay trong phần chi tiết của một dòng PASS. Cố ý hẹp: "Employee has no button Approve" là một phép
    // kiểm quyền THẬT, không phải rule chưa làm.
    private static readonly Regex AdmitsNotShown = new(
        @"not (?:designed|implemented|demonstrated)|no (?:\w+ ){0,2}screen in (?:the )?(?:demo|poc)|not (?:shown|available|included|part of|in) (?:in )?(?:the )?(?:demo|poc)|chưa (?:được )?(?:dựng|thiết kế|hiện thực)|không có màn[^.;]{0,30}(?:demo|poc)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Dòng của một rule tự kiểm: bỏ qua khi agent khai <c>skipped</c>, hoặc khi PASS mà chi tiết tự nhận là chưa làm.</summary>
    public static string FormatRule(string state, string name, string? detail)
        => state == Skip || (state == Pass && AdmitsNotShown.IsMatch(detail ?? string.Empty))
            ? $"{Skip} {name}{(string.IsNullOrEmpty(detail) ? string.Empty : DetailSeparator + detail)}"
            : Format(state == Pass, name, detail);

    /// <summary>Ranh giới giữa tên mục kiểm và phần chi tiết.</summary>
    public const string DetailSeparator = " — ";

    public static string Format(bool pass, string name, string? detail)
        => $"{(pass ? Pass : Fail)} {name}{(string.IsNullOrEmpty(detail) ? string.Empty : DetailSeparator + detail)}";

    public static bool IsPass(string? line) => Trimmed(line).StartsWith(Pass, StringComparison.Ordinal);

    /// <summary>Lời của <c>UatScenarioDrive</c> khi máy ngừng chấm giữa kịch bản. Nằm trong dòng đã LƯU nên không được đổi.</summary>
    public const string InconclusiveFrom = "không kết luận được từ";

    /// <summary>
    /// Dòng PASS của lượt lái UAT mà máy chỉ chấm được phần đầu kịch bản: không thấy gãy, nhưng phần sau CHƯA được kiểm.
    /// Vẫn là PASS (không mở vòng sửa cho một thứ chưa kết luận), chỉ là không được đếm như một kịch bản đã chấm trọn.
    /// </summary>
    public static bool IsPartial(string? line) => IsPass(line) && AdmitsPartial(line);

    internal static bool AdmitsPartial(string? detail) => (detail ?? string.Empty).Contains(InconclusiveFrom, StringComparison.Ordinal);

    public static bool IsFail(string? line) => Trimmed(line).StartsWith(Fail, StringComparison.Ordinal);

    public static bool IsSkip(string? line) => Trimmed(line).StartsWith(Skip, StringComparison.Ordinal);

    /// <summary>Phần sau chữ PASS/FAIL/SKIP: <c>"&lt;tên&gt; — chi tiết"</c>.</summary>
    public static string Body(string? line)
    {
        var text = Trimmed(line);
        return IsPass(text) || IsFail(text) || IsSkip(text) ? text[Pass.Length..].Trim() : text;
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
