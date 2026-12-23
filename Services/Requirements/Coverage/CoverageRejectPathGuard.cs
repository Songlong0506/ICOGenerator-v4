using System.Text.RegularExpressions;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Localization;

namespace ICOGenerator.Services.Requirements.Coverage;

/// <summary>
/// Chốt chặn TẤT ĐỊNH: người dùng đã kể có bước DUYỆT mà cả bản đồ không chỗ nào nói <b>bị từ chối thì sao</b> ⇒ thêm
/// một câu hỏi cho nhóm «Luồng ngoại lệ» và mở lại dòng đó.
/// <para>
/// Vì sao prompt không đủ: nhóm ngoại lệ lên <c>[RÕ]</c> khi có một tình huống hỏng bất kỳ. Ca thật (lập ca sản xuất):
/// người dùng kể cách xử lý khi có người vắng, nhóm đóng lại, BA không bao giờ hỏi đơn tăng ca bị từ chối thì đi đâu —
/// và bản đặc tả tự nghĩ ra câu trả lời.
/// </para>
/// <para>
/// Chỉ hỏi MỘT lần: đã có câu hỏi nào nhắc tới từ chối (mở hay đã trả lời), hoặc bản đồ đã nhắc tới nó dù để nói "không
/// có từ chối", thì im. Chi tiết "từng bước duyệt một" là việc của prompt, đọc được nghĩa.
/// </para>
/// </summary>
public static class CoverageRejectPathGuard
{
    private static readonly Regex Approval = new(@"\bduyệt\b|\bapprov", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex NoApproval = new(
        @"không (?:cần|có|phải)[^.;,]{0,20}duyệt|tự động duyệt|no approval", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Rejection = new(
        @"từ chối|không (?:được )?duyệt|không đồng ý|trả lại|\breject|\bdeclin|\breturn(?:ed)? to", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static void Apply(IReadOnlyList<CoverageMapItem> items, IList<OpenQuestionEntry> questions)
    {
        var exceptions = items.FirstOrDefault(i => i.Key == CoverageGroupKey.Exceptions);
        // Nhóm chưa hỏi tới thì BA còn đang trên đường tới đó — chỉ chặn lúc nó sắp được coi là xong.
        if (exceptions == null || exceptions.Status is not (CoverageStatus.Clear or CoverageStatus.NotApplicable))
            return;

        var known = items.SelectMany(i => i.Known).ToList();
        if (!known.Any(k => Approval.IsMatch(k) && !NoApproval.IsMatch(k)))
            return;
        if (known.Any(Rejection.IsMatch) || questions.Any(q => Rejection.IsMatch(q.Text)))
            return;

        // CoveragePendingGuard chỉ hạ [RÕ]; [KHÔNG ÁP DỤNG] thì phải mở lại ở đây.
        exceptions.Status = CoverageStatus.Partial;
        questions.Add(new OpenQuestionEntry { Group = exceptions.Label, Text = Loc.T("CoverageRejectPathGuard.Question") });
    }
}
