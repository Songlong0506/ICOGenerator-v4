using ICOGenerator.Domain.Enums;

namespace ICOGenerator.Domain;

/// <summary>
/// MỘT lần một dự án gặp lại khoảng trống của một <see cref="AgentChecklistItem"/> — mỗi (mục, dự án) tối đa
/// một dòng, nên số dòng của một mục chính là số dự án khác nhau đã chứng thực nó.
///
/// <para>
/// Vì sao phải ghi lại thay vì chỉ bỏ qua bài học trùng: một khoảng trống gặp ở 40 dự án và một khoảng
/// trống gặp đúng một lần trông y hệt nhau nếu kho chỉ giữ dòng đầu tiên. Tín hiệu "lặp lại" là thứ người
/// quản trị cần nhất để biết bài nào đáng giữ, và là thứ duy nhất phân biệt bài học thật với chuyện riêng
/// của một dự án. Bằng chứng của từng lần gặp đi kèm để trang quản trị truy được "gặp ở đâu, nói gì".
/// </para>
/// </summary>
public class AgentChecklistSighting
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid ItemId { get; set; }
    public AgentChecklistItem Item { get; set; } = default!;

    /// <summary>Dự án đã gặp lại khoảng trống. Không có FK (xem AppDbContext): dự án bị xóa thì id treo lại, chỉ mất đường truy nguồn.</summary>
    public Guid? ProjectId { get; set; }

    public ChecklistItemSource SourceKind { get; set; }

    /// <summary>Trích ngắn bằng chứng của lần gặp này (ghi chú / lượt hội thoại / nhận xét). null nếu model không trích.</summary>
    public string? Evidence { get; set; }

    public DateTime SeenAt { get; set; } = DateTime.UtcNow;
}
