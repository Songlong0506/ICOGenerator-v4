using ICOGenerator.Services.Identity;
using Microsoft.Extensions.Logging;

namespace ICOGenerator.Application.UserRoles;

/// <summary>
/// Thu hồi một role IS4 khỏi một user. Role hoặc user rỗng ⇒ <see cref="IdentityServerCallStatus.Invalid"/>, không gọi IS4.
/// <c>Value</c> là kết quả IS4 trả về (<c>false</c> = IS4 từ chối).
/// </summary>
public class WithdrawUserRoleUseCase
{
    private readonly IdentityServerService _identityServer;
    private readonly ILogger<WithdrawUserRoleUseCase> _logger;

    public WithdrawUserRoleUseCase(IdentityServerService identityServer, ILogger<WithdrawUserRoleUseCase> logger)
    {
        _identityServer = identityServer;
        _logger = logger;
    }

    public async Task<IdentityServerCallResult<bool>> ExecuteAsync(string? roleName, string? userName)
    {
        roleName = roleName?.Trim() ?? string.Empty;
        userName = userName?.Trim() ?? string.Empty;
        if (roleName.Length == 0 || userName.Length == 0)
            return IdentityServerCallResult<bool>.Invalid();

        var request = new AssignRoleRequest
        {
            ApiResource = _identityServer.ApiName,
            UserName = userName,
            RoleNames = new[] { roleName }
        };

        return await IdentityServerCall.RunAsync(
            () => _identityServer.WithdrawRoleAsync(request),
            _logger,
            (log, ex) => log.LogWarning(ex, "Updating role {RoleName} for {UserName} failed (assign={Assign}).", roleName, userName, false));
    }
}
