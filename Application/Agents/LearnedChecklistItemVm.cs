using ICOGenerator.Domain.Enums;

namespace ICOGenerator.Application.Agents;

/// <summary>
/// Một bài học trong checklist học được, kèm ĐÚNG những gì cần để người quản trị phán đoán nó đúng hay
/// sai: nội dung, vì sao rút ra, bằng chứng gốc, dự án nguồn, đang bật hay tắt — và đã bao nhiêu dự án gặp
/// lại nó (<see cref="ProjectCount"/>): tín hiệu phân biệt bài học thật với chuyện riêng của một dự án.
/// </summary>
public record LearnedChecklistItemVm(
    Guid Id,
    string Text,
    string? Rationale,
    string? Evidence,
    ChecklistItemSource SourceKind,
    Guid? SourceProjectId,
    string? SourceProjectName,
    ChecklistItemStatus Status,
    DateTime CreatedAt,
    int ProjectCount,
    DateTime LastSeenAt,
    IReadOnlyList<ChecklistSourceProject> SeenIn,
    string? MergedIntoText)
{
    public bool IsActive => Status == ChecklistItemStatus.Active;

    /// <summary>Do HỆ THỐNG cất đi (vượt trần, bị gộp) — trang quản trị gập chúng lại để không lấn phần cần đọc.</summary>
    public bool IsSetAside => Status is ChecklistItemStatus.DisabledByOverflow or ChecklistItemStatus.Merged;
}
