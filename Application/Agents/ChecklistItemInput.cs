namespace ICOGenerator.Application.Agents;

/// <summary>Một dòng người dùng gửi lên từ form checklist (tick bật/tắt + nội dung đã sửa tại chỗ).</summary>
public class ChecklistItemInput
{
    public Guid Id { get; set; }
    public string? Text { get; set; }
    public bool Enabled { get; set; }
}
