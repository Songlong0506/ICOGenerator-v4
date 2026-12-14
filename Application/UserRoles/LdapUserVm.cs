using ICOGenerator.Services.Identity;

namespace ICOGenerator.Application.UserRoles;

/// <summary>
/// Người dùng LDAP như màn User Roles hiển thị. Chỉ giữ các trường UI cần, không đẩy toàn bộ thông tin
/// LDAP xuống trình duyệt.
/// </summary>
public sealed record LdapUserVm(string UserName, string DisplayName, string Email, string Department)
{
    public static LdapUserVm From(LdapUserResponse u) => new(
        u.UserName,
        string.IsNullOrWhiteSpace(u.DisplayName) ? u.UserName : u.DisplayName,
        u.Email,
        string.IsNullOrWhiteSpace(u.Department) ? u.OrganizationUnit : u.Department);
}
