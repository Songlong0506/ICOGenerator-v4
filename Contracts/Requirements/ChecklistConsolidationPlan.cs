namespace ICOGenerator.Contracts.Requirements;

/// <summary>
/// Kết quả có cấu trúc của vòng gộp checklist (<c>Shared/checklist-consolidate.v1.md</c>): các nhóm mục trùng
/// ý nhau trong MỘT bucket. Không nhóm nào ⇒ <c>{ "groups": [] }</c>, câu trả lời hợp lệ và thường gặp.
/// </summary>
public class ChecklistConsolidationPlan
{
    public List<ChecklistMergeGroup> Groups { get; set; } = new();
}

/// <summary>Một nhóm trùng ý: giữ <see cref="Keep"/>, gộp các mục trong <see cref="Merge"/> vào nó. Mọi mã là mã tham chiếu kiểu <c>"C3"</c>.</summary>
public class ChecklistMergeGroup
{
    public string Keep { get; set; } = string.Empty;

    public List<string> Merge { get; set; } = new();
}
