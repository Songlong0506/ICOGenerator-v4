using ICOGenerator.Localization;
using ICOGenerator.Application.Roles;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Identity;
using ICOGenerator.Services.Security;
using Microsoft.AspNetCore.Mvc;
using ICOGenerator.Web.Filters;

namespace ICOGenerator.Controllers;

/// <summary>
/// Màn hình gán / thu hồi role cho người dùng trên Bosch IdentityServer (IS4). Trang chỉ render khung;
/// bảng role (<c>Roles</c>) nạp bằng AJAX khi vào trang, bấm một role mở popup người dùng của role đó
/// (<c>UsersByRole</c>) — trong popup tìm user LDAP (<c>SearchUsers</c>) để <c>Assign</c>, xóa từng hàng
/// bằng <c>Withdraw</c>. Mọi lời gọi ra IS4 bọc try/catch để IS4 lỗi/không với tới (hoặc chạy ở
/// chế độ đăng nhập cục bộ không có access_token) chỉ trả thông báo, không làm sập trang.
///
/// <para>Trang này cũng chứa popup <b>Permissions</b> (ma trận Roles &amp; Permissions, lưu qua
/// <c>RolesController.Update</c>). Vì thế vào trang chỉ cần MỘT trong hai quyền <c>UserRolesView</c> /
/// <c>AdministrationManageRoles</c>; các endpoint gọi IS4 vẫn đòi riêng <c>UserRolesView</c> (đọc) /
/// <c>UserRolesManage</c> (ghi), nên người chỉ có quyền cấu hình ma trận không chạm được dữ liệu IS4.</para>
/// </summary>
[RequirePermission(AppPermission.UserRolesView, AppPermission.AdministrationManageRoles)]
public class UserRolesController : Controller
{
    private readonly IdentityServerService _identityServer;
    private readonly IPermissionService _permissions;
    private readonly GetRolePermissionMatrixQuery _getRolePermissionMatrixQuery;
    private readonly SyncRolePermissionsWithIdentityServerUseCase _syncRolePermissionsUseCase;
    private readonly ILogger<UserRolesController> _logger;

    public UserRolesController(
        IdentityServerService identityServer,
        IPermissionService permissions,
        GetRolePermissionMatrixQuery getRolePermissionMatrixQuery,
        SyncRolePermissionsWithIdentityServerUseCase syncRolePermissionsUseCase,
        ILogger<UserRolesController> logger)
    {
        _identityServer = identityServer;
        _permissions = permissions;
        _getRolePermissionMatrixQuery = getRolePermissionMatrixQuery;
        _syncRolePermissionsUseCase = syncRolePermissionsUseCase;
        _logger = logger;
    }

    public async Task<IActionResult> Index()
    {
        var canViewUserRoles = await _permissions.HasPermissionAsync(User, AppPermission.UserRolesView);

        // SSO: access_token đã hết hạn ⇒ challenge lại OIDC NGAY khi vào trang (thường im lặng vì phiên IdP
        // còn sống) để lấy token mới, tránh vào trang rồi mới thấy mọi thứ rỗng. Ở chế độ cục bộ luôn false
        // ⇒ render bình thường. Người chỉ vào để cấu hình ma trận quyền thì không cần token IS4.
        if (canViewUserRoles && await _identityServer.IsSessionExpiredAsync())
            return RedirectToAction("ReAuth", "Account", new { returnUrl = Url.Action(nameof(Index)) });

        // Ma trận cho popup Permissions — chỉ nạp khi được cấu hình quyền; null ⇒ view ẩn nút Permissions.
        // Cột lấy từ danh sách role IS4; cùng lượt đó xoá quyền của role đã mất bên IS4 (null = không lấy được).
        RolePermissionMatrixVm? matrix = null;
        if (await _permissions.HasPermissionAsync(User, AppPermission.AdministrationManageRoles))
        {
            var identityServerRoles = await _syncRolePermissionsUseCase.ExecuteAsync();
            matrix = await _getRolePermissionMatrixQuery.ExecuteAsync(identityServerRoles);
        }

        return View(matrix);
    }

    // Phiên SSO hết hạn giữa chừng (trang mở lâu rồi mới thao tác AJAX): trả tín hiệu authExpired + loginUrl
    // để JS đá người dùng sang endpoint ReAuth (challenge lại OIDC). Trả HTTP 200 để helper fetch phía JS
    // đọc được body thay vì nuốt thành lỗi chung.
    private IActionResult SessionExpiredJson() => Json(new
    {
        ok = false,
        authExpired = true,
        message = Loc.T("UserRolesController.SessionExpiredJson"),
        loginUrl = Url.Action("ReAuth", "Account", new { returnUrl = Url.Action(nameof(Index)) })
    });

    // Danh sách role của API resource — đổ vào bảng role của trang.
    [HttpGet]
    [RequirePermission(AppPermission.UserRolesView)]
    public async Task<IActionResult> Roles()
    {
        try
        {
            var roles = await _identityServer.GetAllRolesAsync();
            return Json(new { ok = true, items = roles.Select(r => new { id = r.Id, name = r.Name }) });
        }
        catch (IdentityServerSessionExpiredException)
        {
            return SessionExpiredJson();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not fetch the role list from IdentityServer.");
            return Json(new { ok = false, message = Loc.T("UserRolesController.Roles") });
        }
    }

    // Gợi ý người dùng LDAP cho ô autocomplete trong popup người dùng của role. Bỏ qua từ khóa quá ngắn để không spam IS4.
    [HttpGet]
    [RequirePermission(AppPermission.UserRolesView)]
    public async Task<IActionResult> SearchUsers(string searchKey)
    {
        searchKey = searchKey?.Trim() ?? string.Empty;
        if (searchKey.Length < 2)
            return Json(new { ok = true, items = Array.Empty<object>() });

        try
        {
            var users = await _identityServer.SearchLdapUserAsync(searchKey);
            return Json(new { ok = true, items = users.Select(MapUser) });
        }
        catch (IdentityServerSessionExpiredException)
        {
            return SessionExpiredJson();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "LDAP user lookup failed for search key {SearchKey}.", searchKey);
            return Json(new { ok = false, message = Loc.T("UserRolesController.SearchUsers") });
        }
    }

    // Người dùng đang có một role — đổ vào popup của role đó, mỗi hàng có icon xóa (Withdraw).
    [HttpGet]
    [RequirePermission(AppPermission.UserRolesView)]
    public async Task<IActionResult> UsersByRole(string roleName)
    {
        roleName = roleName?.Trim() ?? string.Empty;
        if (roleName.Length == 0)
            return Json(new { ok = true, items = Array.Empty<object>() });

        try
        {
            var users = await _identityServer.GetUsersByRoleAsync(new UserByRoleRequest { RoleKeys = new[] { roleName } });
            return Json(new { ok = true, items = users.Select(MapUser) });
        }
        catch (IdentityServerSessionExpiredException)
        {
            return SessionExpiredJson();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not fetch the user list for role {RoleName}.", roleName);
            return Json(new { ok = false, message = Loc.T("UserRolesController.UsersByRole") });
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequirePermission(AppPermission.UserRolesManage)]
    public Task<IActionResult> Assign(string roleName, string userName) =>
        AssignOrWithdrawAsync(roleName, userName, assign: true);

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequirePermission(AppPermission.UserRolesManage)]
    public Task<IActionResult> Withdraw(string roleName, string userName) =>
        AssignOrWithdrawAsync(roleName, userName, assign: false);

    private async Task<IActionResult> AssignOrWithdrawAsync(string roleName, string userName, bool assign)
    {
        roleName = roleName?.Trim() ?? string.Empty;
        userName = userName?.Trim() ?? string.Empty;
        if (roleName.Length == 0 || userName.Length == 0)
            return Json(new { ok = false, message = Loc.T("UserRolesController.AssignOrWithdrawAsync") });

        var request = new AssignRoleRequest
        {
            ApiResource = _identityServer.ApiName,
            UserName = userName,
            RoleNames = new[] { roleName }
        };

        try
        {
            var success = assign
                ? await _identityServer.AssignRoleAsync(request)
                : await _identityServer.WithdrawRoleAsync(request);

            if (!success)
                return Json(new { ok = false, message = Loc.T("UserRolesController.AssignOrWithdrawAsync.2") });

            return Json(new
            {
                ok = true,
                message = assign
                    ? Loc.T("UserRolesController.AssignOrWithdrawAsync.3", roleName, userName)
                    : Loc.T("UserRolesController.AssignOrWithdrawAsync.4", roleName, userName)
            });
        }
        catch (IdentityServerSessionExpiredException)
        {
            return SessionExpiredJson();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Updating role {RoleName} for {UserName} failed (assign={Assign}).", roleName, userName, assign);
            return Json(new { ok = false, message = Loc.T("UserRolesController.AssignOrWithdrawAsync.5") });
        }
    }

    // Chỉ trả về các trường cần cho UI (không đẩy toàn bộ thông tin LDAP xuống trình duyệt).
    private static object MapUser(LdapUserResponse u) => new
    {
        userName = u.UserName,
        displayName = string.IsNullOrWhiteSpace(u.DisplayName) ? u.UserName : u.DisplayName,
        email = u.Email,
        department = string.IsNullOrWhiteSpace(u.Department) ? u.OrganizationUnit : u.Department
    };
}
