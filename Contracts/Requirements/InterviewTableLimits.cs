namespace ICOGenerator.Contracts.Requirements;

/// <summary>
/// Trần kích thước của bảng sửa được trên màn Requirements — MỘT chỗ duy nhất cho cả server (builder chuẩn
/// hoá, khối VIEW AS của POC) lẫn trình duyệt (nút "+ Thêm vai trò" đọc qua
/// <c>RequirementScreenText.Vocabulary()["limits"]</c>). Hai bên lệch nhau là đúng đường hỏng mà trần sinh ra
/// để bịt: trình duyệt cho thêm một dòng rồi server nuốt im lặng lúc lưu.
/// <para>
/// Con số được chọn theo dự án nghiệp vụ lớn thật (CMMS nhà máy: sửa chữa + bảo trì định kỳ + kho, 11–12
/// vai). Trần thấp hơn buộc nhồi nhiều vai vào một cột ("PC (Production Control, Admin, Plant manager…)"),
/// tức bản demo mất luôn người xem dashboard.
/// </para>
/// <para>
/// Trần của bảng LUỒNG không ở đây: bảng đó do BA tự ráp, không ai sửa trên trình duyệt — xem
/// <c>FlowMapBuilder.MaxFlows</c>.
/// </para>
/// </summary>
public static class InterviewTableLimits
{
    /// <summary>Trần số vai của bảng phân quyền và của khối VIEW AS trong POC.</summary>
    public const int MaxRoles = 12;
}
