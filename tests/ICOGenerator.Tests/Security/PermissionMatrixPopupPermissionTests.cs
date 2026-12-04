using System.Reflection;
using ICOGenerator.Controllers;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Domain.Security;
using ICOGenerator.Services.Security;
using Xunit;

namespace ICOGenerator.Tests.Security;

// Popup «Xem bảng phân quyền» ở trang Requirements: ẩn nút ở View chỉ là bề mặt — cả hai endpoint của popup
// phải đòi ĐỦ RequirementsManage lẫn RequirementsPermissionMatrix (hai attribute xếp chồng = AND).
public class PermissionMatrixPopupPermissionTests
{
    [Theory]
    [InlineData(nameof(RequirementsController.PermissionMatrix))]
    [InlineData(nameof(RequirementsController.ConfirmPermissionMatrix))]
    public void PopupEndpoints_RequireManageAndPermissionMatrix(string action)
    {
        var method = typeof(RequirementsController).GetMethod(action, BindingFlags.Public | BindingFlags.Instance)!;

        // Mỗi attribute là một nhóm OR; xếp nhiều attribute là AND — nên mỗi quyền phải đứng MỘT MÌNH một attribute.
        var groups = method.GetCustomAttributes<RequirePermissionAttribute>()
            .Select(a => (AppPermission[])a.Arguments![0]!)
            .ToList();

        Assert.Contains(groups, g => g.Length == 1 && g[0] == AppPermission.RequirementsManage);
        Assert.Contains(groups, g => g.Length == 1 && g[0] == AppPermission.RequirementsPermissionMatrix);
    }

    [Fact]
    public void Catalog_ListsPermissionMatrix_UnderRequirements()
    {
        var screen = PermissionCatalog.Screens.Single(s => s.ViewPermission == AppPermission.RequirementsView);
        Assert.Contains(AppPermission.RequirementsPermissionMatrix, screen.Permissions);
    }
}
