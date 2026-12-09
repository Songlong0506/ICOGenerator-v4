using ICOGenerator.Domain.Security;

namespace ICOGenerator.Configuration;

/// <summary>
/// Cấu hình đăng nhập (bind từ section "IdentityServer"). Mặc định app bắt buộc đăng nhập SSO qua
/// IdentityServer; riêng khi <see cref="LocalRole"/> có giá trị thì bỏ qua SSO và tự đăng nhập cục bộ
/// (xem <see cref="IsLocalLogin"/>). Phần bridge (xem <c>SsoUserProvisioner</c>) ánh xạ danh tính SSO về
/// một AppUser theo claim "username" (chưa có thì tự tạo) để gắn quyền sở hữu, hoặc từ chối truy cập khi
/// thiếu username. Vai trò của phiên KHÔNG lưu DB: lấy từ role claim qua <see cref="MapRoles"/> rồi phát
/// thành các claim Role (tên role IS4).
/// </summary>
public class IdentityServerSettings
{
    public const string SectionName = "IdentityServer";

    /// <summary>
    /// Role phát cho phiên đăng nhập cục bộ — đồng thời là CÔNG TẮC chọn kiểu đăng nhập: trống/thiếu ⇒ SSO
    /// bình thường; có giá trị ⇒ KHÔNG có SSO, app tự đăng nhập và phát claim Role là CHÍNH role IS4 này
    /// (vd "HCP_IDEAAPP_API.ITA.DEV"), cùng dạng với phiên SSO nên ma trận quyền không phân biệt hai chế độ
    /// và mọi role IS4 (kể cả role mới tạo) đều thử được cục bộ. Ở chế độ đó config là NGUỒN DUY NHẤT của
    /// vai trò (không có IdP, DB không lưu vai trò). Mặc định <c>null</c> có chủ đích: quên key thì rơi về
    /// SSO, không bao giờ rơi về "ai cũng là Admin". PHẢI là property (có set) — ConfigurationBinder bỏ qua
    /// field, field thì key trong appsettings không bao giờ được đọc. Chỉ dùng cho dev/nội bộ.
    /// </summary>
    public string? LocalRole { get; set; }

    /// <summary>True khi <see cref="LocalRole"/> có giá trị ⇒ tự đăng nhập cục bộ, không dùng SSO.</summary>
    public bool IsLocalLogin => !string.IsNullOrWhiteSpace(LocalRole);

    /// <summary>Role IS4 của phiên cục bộ ở dạng chuẩn (<see cref="RoleNames.Normalize"/>); rỗng khi SSO.</summary>
    public string LocalRoleName => RoleNames.Normalize(LocalRole);

    /// <summary>
    /// Username của user cục bộ: nhãn ngắn của role ("HCP_IDEAAPP_API.ITA.ADMIN" ⇒ "ADMIN"). User được tra
    /// không phân biệt hoa/thường nên user "Admin" tạo trước đây vẫn được dùng lại.
    /// </summary>
    public string LocalUsername => RoleNames.ShortLabel(LocalRoleName);

    /// <summary>
    /// Chặn lúc khởi động một <see cref="LocalRole"/> không phải tên role IS4 (không có dấu chấm, vd "Admn",
    /// hay các giá trị cũ "Admin"/"TeamDev"/"User"): phiên sẽ mang một role không có trong ma trận ⇒ không có
    /// quyền gì, mọi trang AccessDenied mà không nói vì sao. Dừng app ngay với thông báo rõ thay vì thế.
    /// </summary>
    public void EnsureValid()
    {
        if (IsLocalLogin && !LocalRoleName.Contains('.'))
            throw new InvalidOperationException(
                $"IdentityServer:LocalRole = '{LocalRole}' is not an IdentityServer role name. Use the full role name, " +
                $"e.g. '{RoleNames.Admin}', or leave it empty to sign in with SSO.");
    }

    /// <summary>URL gốc IdentityServer (Authority) — dùng để lấy metadata OIDC.</summary>
    public string BaseURL { get; set; } = string.Empty;

    /// <summary>Tên API scope xin thêm khi đăng nhập (ngoài openid/profile/email). Trống ⇒ bỏ qua.</summary>
    public string APIName { get; set; } = string.Empty;

    /// <summary>Client Id đăng ký với IdentityServer.</summary>
    public string Client_Id { get; set; } = string.Empty;

    /// <summary>Client secret cho confidential client. Trống ⇒ client public (implicit/PKCE) như mẫu Bosch.
    /// KHÔNG commit secret thật; nạp qua biến môi trường IdentityServer__ClientSecret hoặc user-secrets.</summary>
    public string ClientSecret { get; set; } = string.Empty;

    /// <summary>response_type OIDC. Mặc định "token id_token" (implicit) theo mẫu Bosch.</summary>
    public string ResponseType { get; set; } = "token id_token";

    /// <summary>Bắt buộc HTTPS khi lấy metadata. Mẫu Bosch để false (IdP nội bộ chứng chỉ tự ký).</summary>
    public bool RequireHttpsMetadata { get; set; }

    /// <summary>
    /// Tập role claim của SSO ⇒ tập role của phiên: chính các tên role IS4, chỉ chuẩn hoá (xem
    /// <see cref="RoleNames.Normalize"/>), bỏ rỗng và trùng — KHÔNG ánh xạ qua enum nào. Giữ lại TẤT CẢ vì
    /// quyền giữa các role giao nhau chứ không lồng nhau; quyền hiệu lực = hợp quyền của cả tập (xem
    /// <c>PermissionService</c>). Role chưa được cấu hình trong ma trận thì đơn giản không có quyền gì.
    /// </summary>
    public IReadOnlySet<string> MapRoles(IEnumerable<string> ssoRoles)
    {
        var mapped = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in ssoRoles)
        {
            var role = RoleNames.Normalize(raw);
            if (role.Length > 0)
                mapped.Add(role);
        }
        return mapped;
    }
}
