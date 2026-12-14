using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Requirements.Interview;

namespace ICOGenerator.Services.Requirements.Coverage;

/// <summary>
/// Ráp BẢN VÁ của lượt distill (<see cref="CoverageDistillDocument"/>) lên bản đồ + danh sách câu hỏi đang
/// lưu. Model chỉ xuất phần đổi ở lượt này; mọi thứ nó không nhắc tới được GIỮ NGUYÊN.
///
/// <para>
/// <b>Vì sao bản vá chứ không ảnh chụp.</b> Ảnh chụp bắt model chép lại cả 11 dòng lẫn mọi câu hỏi ở mỗi
/// lượt, nên output lớn dần theo độ dài buổi phỏng vấn trong khi phần thật sự đổi chỉ là một hai dòng. Ca
/// <i>E2E PTW Contractor Safety</i> (2026-12-05): 4,4k → 10,5k token output, 26s → 57s trong 15 lượt, rồi
/// vượt mốc ~60s mà gateway cắt kết nối và không lượt distill nào qua được nữa. Bản vá giữ output gần như
/// không đổi theo độ dài buổi. Thêm một cái lợi: một dòng hay một câu hỏi model quên chép lại không còn
/// biến mất trong im lặng.
/// </para>
///
/// <para>
/// <b>Vẫn đọc được một ảnh chụp đầy đủ</b> (prompt cũ bị ghi đè ở Prompt Studio, model lỡ chép lại hết):
/// dòng được thay nguyên dòng nên chép lại là không đổi gì; câu hỏi chép lại không kèm số thứ tự được nhận
/// ra theo câu chữ (<see cref="CoverageQuestionGuard.Comparable"/>) nên không đẻ ra bản trùng. Chỉ còn một
/// khác biệt: ở ảnh chụp, mục bị bỏ sót từng là mục bị xoá — ở đây phải nói thẳng bằng
/// <see cref="CoverageDistillDocument.Dropped"/>.
/// </para>
/// </summary>
public static class CoveragePatch
{
    /// <summary>
    /// Bản đồ sau lượt này: các dòng đang lưu, dòng nào có trong <paramref name="changed"/> thì THAY NGUYÊN
    /// dòng (khớp theo khoá, lỡ thiếu khoá thì theo nhãn — cùng phép so <see cref="CoverageMapParser.IsSameGroup"/>
    /// của mọi tầng nối khác). Dòng mới chưa có trong bản đang lưu được nối vào cuối, nên lượt đầu tiên
    /// (chưa có bản đồ) cho ra đúng các dòng model xuất.
    /// <para>
    /// Trả về danh sách MỚI; <paramref name="existing"/> không bị sửa — <see cref="CoverageKnownLossGuard"/>
    /// còn cần bản cũ nguyên vẹn để đối chiếu.
    /// </para>
    /// </summary>
    public static List<CoverageMapItem> MergeItems(IReadOnlyList<CoverageMapItem> existing, IReadOnlyList<CoverageMapItem> changed)
    {
        var merged = existing.Select(Copy).ToList();
        foreach (var row in changed)
        {
            var index = merged.FindIndex(x => IsSameRow(x, row));
            if (index >= 0)
                merged[index] = row;
            else
                merged.Add(row);
        }
        return merged;
    }

    /// <summary>
    /// Danh sách câu hỏi sau lượt này. Mỗi mục của <paramref name="changes"/>:
    /// <list type="bullet">
    /// <item><c>id</c> trỏ đúng một câu đang có (1..n theo thứ tự khối echo) ⇒ sửa câu đó: trường chữ để
    /// rỗng là GIỮ NGUYÊN, trạng thái lấy theo mục vá (mở lại thì xoá câu trả lời cũ).</item>
    /// <item><c>id</c> = 0 hoặc ngoài khoảng ⇒ câu chữ trùng một câu đang có thì coi là sửa câu đó (model
    /// chép lại thay vì trỏ số); không trùng ⇒ câu MỚI, nối vào cuối.</item>
    /// </list>
    /// Sau cùng mới bỏ các câu có số thứ tự trong <paramref name="dropped"/> — số ngoài khoảng bị lờ đi:
    /// một con số model bịa ra không được phép xoá một câu hỏi còn sống.
    /// <para>
    /// Số thứ tự là vị trí trong <paramref name="existing"/>, và caller phải truyền ĐÚNG danh sách đã echo
    /// cho lượt distill (<c>RequirementCoverageService.BuildQuestionNote</c> và đường ghi cùng đọc
    /// <c>Project.OpenQuestions</c> trước khi ghi đè).
    /// </para>
    /// </summary>
    public static List<OpenQuestionEntry> MergeQuestions(
        IReadOnlyList<OpenQuestionEntry> existing, IEnumerable<CoverageQuestionChange>? changes, IEnumerable<int>? dropped)
    {
        var merged = existing.Select(Copy).ToList();
        // Giữ tham chiếu theo VỊ TRÍ GỐC: số thứ tự model trỏ tới là số của khối echo, không phải của danh
        // sách đang lớn dần bên dưới.
        var original = merged.ToList();

        foreach (var change in changes ?? Enumerable.Empty<CoverageQuestionChange>())
        {
            if (change == null)
                continue;

            var target = change.Id >= 1 && change.Id <= original.Count
                ? original[change.Id - 1]
                : FindByText(original, change.Text);

            if (target != null)
            {
                Apply(target, change);
                continue;
            }

            if (!string.IsNullOrWhiteSpace(change.Text))
                merged.Add(Copy(change));
        }

        var drop = (dropped ?? Enumerable.Empty<int>())
            .Where(id => id >= 1 && id <= original.Count)
            .Select(id => original[id - 1])
            .ToHashSet(ReferenceEqualityComparer.Instance);

        return merged.Where(q => !drop.Contains(q)).ToList();
    }

    private static bool IsSameRow(CoverageMapItem a, CoverageMapItem b)
        => a.Key.Length > 0 && b.Key.Length > 0
            ? string.Equals(a.Key, b.Key, StringComparison.OrdinalIgnoreCase)
            : CoverageMapParser.IsSameGroup(a.Label, b.Label);

    private static OpenQuestionEntry? FindByText(IEnumerable<OpenQuestionEntry> questions, string? text)
    {
        var comparable = CoverageQuestionGuard.Comparable(text);
        return comparable.Length == 0
            ? null
            : questions.FirstOrDefault(q => CoverageQuestionGuard.Comparable(q.Text) == comparable);
    }

    private static void Apply(OpenQuestionEntry target, OpenQuestionEntry change)
    {
        if (!string.IsNullOrWhiteSpace(change.Text))
            target.Text = change.Text;
        if (!string.IsNullOrWhiteSpace(change.Group))
            target.Group = change.Group;

        // Trạng thái đi qua đúng bộ chuẩn hoá của đường đọc (giá trị lạ ⇒ MỞ), nên một mục vá chỉ muốn
        // sửa câu chữ mà để trạng thái mặc định thì câu ấy đứng MỞ — hỏi thêm một câu, không bỏ sót một câu.
        target.Status = InterviewOutlookParser.NormalizeStatus(change.Status);
        target.Answer = target.IsOpen
            ? string.Empty
            : string.IsNullOrWhiteSpace(change.Answer) ? target.Answer : change.Answer;
    }

    private static CoverageMapItem Copy(CoverageMapItem x) => new()
    {
        Key = x.Key,
        Label = x.Label,
        IsCore = x.IsCore,
        Status = x.Status,
        Known = x.Known.ToList()
    };

    private static OpenQuestionEntry Copy(OpenQuestionEntry x) => new()
    {
        Group = x.Group,
        Text = x.Text,
        Status = x.Status,
        Answer = x.Answer
    };
}
