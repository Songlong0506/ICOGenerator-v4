using ICOGenerator.Services.Identity;

namespace ICOGenerator.Application.UserRoles;

/// <summary>
/// access_token SSO của phiên hiện tại đã hết hạn chưa — màn User Roles hỏi lúc vào trang để challenge lại
/// OIDC ngay thay vì để người dùng thấy mọi thứ rỗng. Ở chế độ đăng nhập cục bộ luôn <c>false</c>.
/// </summary>
public class IsIdentityServerSessionExpiredQuery
{
    private readonly IdentityServerService _identityServer;

    public IsIdentityServerSessionExpiredQuery(IdentityServerService identityServer) => _identityServer = identityServer;

    public Task<bool> ExecuteAsync() => _identityServer.IsSessionExpiredAsync();
}
