using ICOGenerator.Services.Identity;
using Microsoft.Extensions.Logging;

namespace ICOGenerator.Application.UserRoles;

/// <summary>
/// Gợi ý người dùng LDAP cho ô autocomplete trong popup người dùng của role. Từ khóa dưới 2 ký tự trả
/// danh sách rỗng, không gọi IS4, để không spam IS4.
/// </summary>
public class SearchLdapUsersQuery
{
    private const int MinSearchKeyLength = 2;

    private readonly IdentityServerService _identityServer;
    private readonly ILogger<SearchLdapUsersQuery> _logger;

    public SearchLdapUsersQuery(IdentityServerService identityServer, ILogger<SearchLdapUsersQuery> logger)
    {
        _identityServer = identityServer;
        _logger = logger;
    }

    public async Task<IdentityServerCallResult<IReadOnlyList<LdapUserVm>>> ExecuteAsync(string? searchKey)
    {
        searchKey = searchKey?.Trim() ?? string.Empty;
        if (searchKey.Length < MinSearchKeyLength)
            return IdentityServerCallResult<IReadOnlyList<LdapUserVm>>.Ok(Array.Empty<LdapUserVm>());

        return await IdentityServerCall.RunAsync<IReadOnlyList<LdapUserVm>>(
            async () => (await _identityServer.SearchLdapUserAsync(searchKey)).Select(LdapUserVm.From).ToList(),
            _logger,
            (log, ex) => log.LogWarning(ex, "LDAP user lookup failed for search key {SearchKey}.", searchKey));
    }
}
