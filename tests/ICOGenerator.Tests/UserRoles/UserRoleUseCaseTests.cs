using ICOGenerator.Application.UserRoles;
using ICOGenerator.Configuration;
using ICOGenerator.Services.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ICOGenerator.Tests.UserRoles;

/// <summary>
/// Các use case của màn User Roles: tham số rỗng / quá ngắn không được gọi IS4, và lỗi IS4 được đổi thành
/// trạng thái thay vì ném ra controller. IdentityServerService dựng không có HttpClient nên nếu use case lỡ
/// gọi IS4 thì test sẽ ném.
/// </summary>
public class UserRoleUseCaseTests
{
    private static IdentityServerService NoNetwork() =>
        new(null!, null!, new ConfigurationBuilder().Build(), new IdentityServerSettings());

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" a ")]
    public async Task SearchUsers_short_key_returns_empty_without_calling_IS4(string? key)
    {
        var result = await new SearchLdapUsersQuery(NoNetwork(), NullLogger<SearchLdapUsersQuery>.Instance)
            .ExecuteAsync(key);

        Assert.Equal(IdentityServerCallStatus.Ok, result.Status);
        Assert.Empty(result.Value!);
    }

    [Fact]
    public async Task UsersByRole_blank_role_returns_empty_without_calling_IS4()
    {
        var result = await new GetUsersByRoleQuery(NoNetwork(), NullLogger<GetUsersByRoleQuery>.Instance)
            .ExecuteAsync("  ");

        Assert.Equal(IdentityServerCallStatus.Ok, result.Status);
        Assert.Empty(result.Value!);
    }

    [Theory]
    [InlineData("", "user")]
    [InlineData("Admin", " ")]
    [InlineData(null, null)]
    public async Task Assign_and_withdraw_reject_blank_input(string? role, string? user)
    {
        var assign = await new AssignUserRoleUseCase(NoNetwork(), NullLogger<AssignUserRoleUseCase>.Instance)
            .ExecuteAsync(role, user);
        var withdraw = await new WithdrawUserRoleUseCase(NoNetwork(), NullLogger<WithdrawUserRoleUseCase>.Instance)
            .ExecuteAsync(role, user);

        Assert.Equal(IdentityServerCallStatus.Invalid, assign.Status);
        Assert.Equal(IdentityServerCallStatus.Invalid, withdraw.Status);
    }

    [Fact]
    public async Task Expired_session_becomes_status_not_exception()
    {
        var result = await IdentityServerCall.RunAsync<int>(
            () => throw new IdentityServerSessionExpiredException("expired"),
            NullLogger.Instance, (_, _) => Assert.Fail("Phiên hết hạn không phải lỗi cần ghi log."));

        Assert.Equal(IdentityServerCallStatus.SessionExpired, result.Status);
    }

    [Fact]
    public async Task Other_failure_is_logged_and_becomes_failed()
    {
        Exception? logged = null;
        var result = await IdentityServerCall.RunAsync<int>(
            () => throw new HttpRequestException("down"),
            NullLogger.Instance, (_, ex) => logged = ex);

        Assert.Equal(IdentityServerCallStatus.Failed, result.Status);
        Assert.IsType<HttpRequestException>(logged);
    }

    [Fact]
    public void Ldap_user_falls_back_to_user_name_and_organization_unit()
    {
        var vm = LdapUserVm.From(new LdapUserResponse { UserName = "abc1hc", OrganizationUnit = "MS/ECD" });

        Assert.Equal("abc1hc", vm.DisplayName);
        Assert.Equal("MS/ECD", vm.Department);
    }
}
