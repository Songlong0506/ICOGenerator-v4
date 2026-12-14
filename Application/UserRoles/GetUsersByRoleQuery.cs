using ICOGenerator.Services.Identity;
using Microsoft.Extensions.Logging;

namespace ICOGenerator.Application.UserRoles;

/// <summary>Người dùng đang có một role — đổ vào popup của role đó. Tên role rỗng ⇒ danh sách rỗng.</summary>
public class GetUsersByRoleQuery
{
    private readonly IdentityServerService _identityServer;
    private readonly ILogger<GetUsersByRoleQuery> _logger;

    public GetUsersByRoleQuery(IdentityServerService identityServer, ILogger<GetUsersByRoleQuery> logger)
    {
        _identityServer = identityServer;
        _logger = logger;
    }

    public async Task<IdentityServerCallResult<IReadOnlyList<LdapUserVm>>> ExecuteAsync(string? roleName)
    {
        roleName = roleName?.Trim() ?? string.Empty;
        if (roleName.Length == 0)
            return IdentityServerCallResult<IReadOnlyList<LdapUserVm>>.Ok(Array.Empty<LdapUserVm>());

        return await IdentityServerCall.RunAsync<IReadOnlyList<LdapUserVm>>(
            async () => (await _identityServer.GetUsersByRoleAsync(new UserByRoleRequest { RoleKeys = new[] { roleName } }))
                .Select(LdapUserVm.From)
                .ToList(),
            _logger,
            (log, ex) => log.LogWarning(ex, "Could not fetch the user list for role {RoleName}.", roleName));
    }
}
