using ICOGenerator.Services.Identity;
using Microsoft.Extensions.Logging;

namespace ICOGenerator.Application.UserRoles;

/// <summary>
/// Gán một role IS4 cho một user. Role hoặc user rỗng ⇒ <see cref="IdentityServerCallStatus.Invalid"/>, không gọi IS4.
/// <c>Value</c> là kết quả IS4 trả về (<c>false</c> = IS4 từ chối).
/// </summary>
public class AssignUserRoleUseCase
{
    private readonly IdentityServerService _identityServer;
    private readonly ILogger<AssignUserRoleUseCase> _logger;

    public AssignUserRoleUseCase(IdentityServerService identityServer, ILogger<AssignUserRoleUseCase> logger)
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
            () => _identityServer.AssignRoleAsync(request),
            _logger,
            (log, ex) => log.LogWarning(ex, "Updating role {RoleName} for {UserName} failed (assign={Assign}).", roleName, userName, true));
    }
}
