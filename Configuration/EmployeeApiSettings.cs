namespace ICOGenerator.Configuration;

/// <summary>
/// Cấu hình đồng bộ OrgUnits/Associates từ employee-api (bind từ section "EmployeeApi"). Job chạy bằng
/// Hangfire theo <see cref="SyncCron"/> — xem <c>Services/Organization/OrganizationSyncJob</c>.
/// </summary>
public class EmployeeApiSettings
{
    public const string SectionName = "EmployeeApi";

    /// <summary>URL gốc employee-api; các path bên dưới tương đối với nó.</summary>
    public string BaseURL { get; set; } = string.Empty;

    /// <summary>Danh sách toàn bộ nhân sự đang làm việc.</summary>
    public string AllAssociatesPath { get; set; } = string.Empty;

    /// <summary>Thông tin nghỉ việc của MỘT người; <c>{0}</c> là chỗ chèn PersonalNumber.</summary>
    public string LeavingInfoPath { get; set; } = string.Empty;

    /// <summary>Danh sách toàn bộ orgUnit.</summary>
    public string OrgUnitsPath { get; set; } = string.Empty;

    /// <summary>
    /// Lịch chạy (cron 5 trường) theo giờ địa phương của máy chủ; <c>appsettings.json</c> đặt 11:00 mỗi
    /// ngày. Đây cũng là công tắc của job: RỖNG ⇒ không lên lịch (xem <see cref="IsEnabled"/>). Mặc định
    /// của CODE là rỗng: thiếu cả section thì không lên lịch gì, thay vì để job thất bại mỗi ngày vì không
    /// có URL/secret. Token gọi API lấy bằng chính client SSO ở section <c>IdentityServer</c> — xem
    /// <c>ClientCredentialTokenProvider</c>.
    /// </summary>
    public string SyncCron { get; set; } = string.Empty;

    /// <summary>Job đồng bộ chỉ chạy khi có lịch — <see cref="SyncCron"/> rỗng là tắt.</summary>
    public bool IsEnabled => !string.IsNullOrWhiteSpace(SyncCron);
}
