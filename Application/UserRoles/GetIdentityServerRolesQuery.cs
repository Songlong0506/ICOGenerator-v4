using ICOGenerator.Services.Identity;
using Microsoft.Extensions.Logging;

namespace ICOGenerator.Application.UserRoles;

/// <summary>Danh sách role của API resource trên IS4 — đổ vào bảng role của màn User Roles.</summary>
public class GetIdentityServerRolesQuery
{
    private readonly IdentityServerService _identityServer;
    private readonly ILogger<GetIdentityServerRolesQuery> _logger;

    public GetIdentityServerRolesQuery(IdentityServerService identityServer, ILogger<GetIdentityServerRolesQuery> logger)
    {
        _identityServer = identityServer;
        _logger = logger;
    }

    public Task<IdentityServerCallResult<IReadOnlyList<IdentityServerRoleVm>>> ExecuteAsync() =>
        IdentityServerCall.RunAsync<IReadOnlyList<IdentityServerRoleVm>>(
            async () => (await _identityServer.GetAllRolesAsync())
                .Select(r => new IdentityServerRoleVm(r.Id, r.Name))
                .ToList(),
            _logger,
            (log, ex) => log.LogWarning(ex, "Could not fetch the role list from IdentityServer."));
}
