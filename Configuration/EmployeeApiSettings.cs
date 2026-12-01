namespace ICOGenerator.Configuration;

/// <summary>
/// Cấu hình đồng bộ OrgUnits/Associates từ employee-api (bind từ section "EmployeeApi"). Job chạy bằng
/// Hangfire theo <see cref="SyncCron"/> — xem <c>Services/Organization/OrganizationSyncJob</c>.
/// </summary>
public class EmployeeApiSettings
{
    public const string SectionName = "EmployeeApi";

    /// <summary>
    /// Bật job đồng bộ. Mặc định của CODE là false: thiếu cả section thì không lên lịch gì, thay vì để
    /// job thất bại mỗi ngày vì không có URL/secret. <c>appsettings.json</c> bật sẵn.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>URL gốc employee-api; các path bên dưới tương đối với nó.</summary>
    public string BaseURL { get; set; } = string.Empty;

    /// <summary>Danh sách toàn bộ nhân sự đang làm việc.</summary>
    public string AllAssociatesPath { get; set; } = string.Empty;

    /// <summary>Thông tin nghỉ việc của MỘT người; <c>{0}</c> là chỗ chèn PersonalNumber.</summary>
    public string LeavingInfoPath { get; set; } = string.Empty;

    /// <summary>Danh sách toàn bộ orgUnit.</summary>
    public string OrgUnitsPath { get; set; } = string.Empty;

    /// <summary>
    /// Lịch chạy (cron 5 trường) theo giờ địa phương của máy chủ. Mặc định 11:00 mỗi ngày. Token gọi API
    /// lấy bằng chính client SSO ở section <c>IdentityServer</c> — xem <c>ClientCredentialTokenProvider</c>.
    /// </summary>
    public string SyncCron { get; set; } = "0 11 * * *";
}
