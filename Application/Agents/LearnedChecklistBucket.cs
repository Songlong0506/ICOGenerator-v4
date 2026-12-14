using ICOGenerator.Domain.Enums;

namespace ICOGenerator.Application.Agents;

/// <summary>
/// Một bucket "checklist học được": bucket CHUNG (<see cref="DepartmentCode"/> = null) hoặc bucket của
/// một phòng ban, cùng các bài học của nó. <see cref="DepartmentName"/> là tên phòng tra từ OrgUnits để
/// hiển thị — mã trần ("50123") không nói gì với người đọc trang này; null khi mã không còn tra được.
///
/// <para>
/// <see cref="Items"/> đã SẮP sẵn theo thứ tự trang hiển thị: đang dùng (điểm cao trước) → đang chờ dự án
/// thứ hai (gặp nhiều trước) → người dùng đã tắt → do hệ thống cất đi. Nhóm cuối chỉ chở tối đa
/// <see cref="GetLearnedChecklistQuery.MaxSetAsideShown"/> mục gần nhất; <see cref="SetAsideCount"/> là tổng
/// thật — chạy lâu ngày nhóm này lên tới hàng nghìn dòng, đổ hết ra là chôn phần cần đọc.
/// </para>
/// </summary>
public record LearnedChecklistBucket(
    string? DepartmentCode,
    string? DepartmentName,
    IReadOnlyList<LearnedChecklistItemVm> Items,
    DateTime? UpdatedAt,
    int SetAsideCount)
{
    /// <summary>Nhãn hiển thị của bucket: tên phòng nếu tra được, ngược lại chính mã.</summary>
    public string? DepartmentLabel => DepartmentName ?? DepartmentCode;

    public int ActiveCount => Items.Count(i => i.IsActive);

    public int PendingCount => Items.Count(i => i.Status == ChecklistItemStatus.Pending);

    /// <summary>Tổng số mục của bucket, kể cả mục bị cất đi không được nạp lên trang.</summary>
    public int TotalCount => Items.Count(i => !i.IsSetAside) + SetAsideCount;

    /// <summary>Dự án nào đã đóng góp bài học vào bucket này — suy từ nguồn và các lần gặp của từng mục.</summary>
    public IReadOnlyList<ChecklistSourceProject> Sources => Items
        .SelectMany(i => i.SeenIn)
        .GroupBy(p => p.ProjectId)
        .Select(g => g.First())
        .ToList();
}
