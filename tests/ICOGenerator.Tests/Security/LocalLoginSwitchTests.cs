using ICOGenerator.Configuration;
using ICOGenerator.Domain.Security;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace ICOGenerator.Tests.Security;

// IdentityServer:LocalRole là công tắc chọn kiểu đăng nhập. Chốt chặn cần giữ: thiếu key hoặc để trống phải
// rơi về SSO (không bao giờ về "ai cũng là Admin"); giá trị trong appsettings phải THẬT SỰ được đọc (LocalRole
// từng bị đổi thành field ⇒ binder bỏ qua, app luôn là Admin cục bộ); và giá trị không phải tên role IS4 phải
// làm app dừng lúc khởi động (EnsureValid) thay vì phát một role không có quyền gì.
public class LocalLoginSwitchTests
{
    private static IdentityServerSettings Bind(string? localRole)
    {
        var values = new Dictionary<string, string?> { ["IdentityServer:BaseURL"] = "https://idp.example/" };
        if (localRole is not null)
            values["IdentityServer:LocalRole"] = localRole;

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build()
            .GetSection(IdentityServerSettings.SectionName).Get<IdentityServerSettings>()!;
    }

    [Fact]
    public void MissingKey_MeansSso()
    {
        var settings = Bind(null);
        Assert.False(settings.IsLocalLogin);
        settings.EnsureValid();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Empty_MeansSso(string raw)
    {
        var settings = Bind(raw);
        Assert.False(settings.IsLocalLogin);
        Assert.Equal("", settings.LocalRoleName);
        settings.EnsureValid();
    }

    [Theory]
    [InlineData("HCP_IDEAAPP_API.ITA.ADMIN", "HCP_IDEAAPP_API.ITA.ADMIN", "ADMIN")]
    [InlineData(" hcp_ideaapp_api.ita.Dev ", "HCP_IDEAAPP_API.ITA.DEV", "DEV")]
    [InlineData("HCP_IDEAAPP_API.ITA.OPERATOR", "HCP_IDEAAPP_API.ITA.OPERATOR", "OPERATOR")]
    public void RoleName_MeansLocalLogin_WithNormalizedRole(string raw, string role, string username)
    {
        var settings = Bind(raw);
        Assert.True(settings.IsLocalLogin);
        Assert.Equal(role, settings.LocalRoleName);
        Assert.Equal(username, settings.LocalUsername);
        settings.EnsureValid();
    }

    [Fact]
    public void AdminRole_MatchesSeededAdmin()
    {
        Assert.Equal(RoleNames.Admin, Bind("HCP_IDEAAPP_API.ITA.ADMIN").LocalRoleName);
    }

    // Giá trị cũ (tên enum đã bỏ) và chuỗi gõ sai: không phải tên role IS4 ⇒ dừng app thay vì lặng lẽ không có quyền.
    [Theory]
    [InlineData("Admin")]
    [InlineData("TeamDev")]
    [InlineData("AAA")]
    public void NotAnIdentityServerRole_FailsValidation(string raw)
    {
        Assert.Throws<InvalidOperationException>(() => Bind(raw).EnsureValid());
    }

    [Fact]
    public void DefaultInstance_IsSso()
    {
        Assert.False(new IdentityServerSettings().IsLocalLogin);
    }
}
