namespace ICOGenerator.Domain.Enums;

/// <summary>
/// Một mục checklist học được có đang được nạp vào prompt BA hay không — và nếu không thì AI hay người
/// đã tắt nó. Tắt chứ không xóa: mục vẫn nằm đó để (a) người dùng bật lại được, (b) vòng harvest sau
/// nhìn thấy và KHÔNG đề xuất lại đúng bài học người dùng vừa loại.
/// </summary>
public enum ChecklistItemStatus
{
    /// <summary>Đang được nạp vào prompt ở mọi lượt chat của các dự án cùng bucket.</summary>
    Active = 0,

    /// <summary>Người dùng tự bỏ tick trên trang quản trị — bài học sai/không muốn BA hỏi nữa.</summary>
    DisabledByUser = 1,

    /// <summary>
    /// Hệ thống tự tắt vì bucket đã vượt trần số mục đang dùng: bài học cũ nhất nhường chỗ cho bài học
    /// mới. Người dùng bật lại được (khi đó mục cũ khác sẽ bị đẩy ra ở vòng harvest sau).
    /// </summary>
    DisabledByOverflow = 2,

    /// <summary>
    /// Mới gặp ở MỘT dự án — chờ dự án thứ hai (khác dự án nguồn) gặp lại cùng khoảng trống thì mới tự bật
    /// (xem <c>ChecklistNoteStore.MinProjectsToActivate</c>). Phần lớn bài học rút ra chỉ đúng cho riêng dự
    /// án sinh ra nó; cho chúng vào prompt ngay là để nhiễu tới tay agent trước khi ai kịp nhìn. Không nằm
    /// trong prompt, không tính vào trần bucket; người quản trị bật tay được. Chờ quá lâu mà không gặp lại
    /// thì bị dọn hẳn (<c>ChecklistNoteStore.PendingExpiryDays</c>).
    /// </summary>
    Pending = 3,

    /// <summary>
    /// Vòng gộp (<c>ChecklistConsolidationService</c>) xác định mục này trùng ý một mục khác và gộp nó vào
    /// đó (<c>AgentChecklistItem.MergedIntoId</c>): số dự án và các lần gặp chuyển sang mục giữ lại. Vẫn
    /// hiện trên trang quản trị, bật lại được — gộp sai thì hoàn tác bằng một cú tick.
    /// </summary>
    Merged = 4
}
