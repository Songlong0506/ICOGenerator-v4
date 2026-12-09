using ICOGenerator.Configuration;
using ICOGenerator.Domain.Security;
using Xunit;

namespace ICOGenerator.Tests.Security;

// Role claim của IdentityServer → role của phiên: CHÍNH tên role IS4, chỉ chuẩn hoá (trim + viết hoa), giữ
// MỌI role (quyền của chúng giao nhau nên không được gộp về role "cao nhất"), bỏ rỗng/trùng. Không còn ánh xạ
// qua enum nào ⇒ role IS4 mới tạo vẫn tới được PermissionService.
public class IdentityServerSettingsTests
{
    [Fact]
    public void MapRoles_KeepsUnknownRoles_Normalized()
    {
        Assert.Equal(
            new[] { "HCP_IDEAAPP_API.ITA.OPERATOR" },
            new IdentityServerSettings().MapRoles(new[] { "  hcp_ideaapp_api.ita.Operator " }).ToArray());
    }

    [Fact]
    public void MapRoles_KeepsEveryRole_AndDeduplicates()
    {
        var roles = new IdentityServerSettings().MapRoles(new[]
        {
            "HCP_IDEAAPP_API.ITA.NORMALUSER", "HCP_IDEAAPP_API.ITA.ADMIN", "hcp_ideaapp_api.ita.admin", "", "   "
        });

        Assert.Equal(new[] { "HCP_IDEAAPP_API.ITA.ADMIN", "HCP_IDEAAPP_API.ITA.NORMALUSER" },
            roles.OrderBy(r => r, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void MapRoles_ReturnsEmpty_WhenNoRolesAtAll()
    {
        Assert.Empty(new IdentityServerSettings().MapRoles(Array.Empty<string>()));
    }

    // Hằng Admin được so bằng == với claim đã chuẩn hoá (PermissionService, ma trận) ⇒ bản thân nó phải ở dạng chuẩn.
    [Fact]
    public void AdminRole_IsNormalized()
    {
        Assert.Equal(RoleNames.Normalize(RoleNames.Admin), RoleNames.Admin);
    }
}
