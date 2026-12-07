using System.Reflection;
using ICOGenerator.Controllers;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Domain.Security;
using ICOGenerator.Services.Security;
using Xunit;

namespace ICOGenerator.Tests.Security;

// Nhân bản dự án có quyền riêng ProjectsClone để popup Permissions bật/tắt độc lập với ProjectsCreate.
// Gác lại cả hai vế: endpoint đòi đúng ProjectsClone (không còn ProjectsCreate), và catalog liệt kê quyền này
// dưới màn Projects — thiếu ở catalog thì popup không có ô để bật.
public class CloneProjectPermissionTests
{
    [Fact]
    public void CloneEndpoint_RequiresProjectsClone_NotProjectsCreate()
    {
        var method = typeof(ProjectsController).GetMethod(nameof(ProjectsController.Clone), BindingFlags.Public | BindingFlags.Instance)!;

        var permissions = method.GetCustomAttributes<RequirePermissionAttribute>()
            .SelectMany(a => (AppPermission[])a.Arguments![0]!)
            .ToList();

        Assert.Equal(new[] { AppPermission.ProjectsClone }, permissions);
    }

    [Fact]
    public void Catalog_ListsProjectsClone_UnderProjects()
    {
        var screen = PermissionCatalog.Screens.Single(s => s.ViewPermission == AppPermission.ProjectsView);
        Assert.Contains(AppPermission.ProjectsClone, screen.Permissions);
    }
}
