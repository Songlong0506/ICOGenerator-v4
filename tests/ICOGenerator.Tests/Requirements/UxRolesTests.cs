using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Requirements.Ux;
using Xunit;

namespace ICOGenerator.Tests.Requirements;

// "Hệ thống" không phải một vai. Cách gọi tiếng Việt nằm ở resource `Cues.SystemActor`, tiếng Anh ở code — ca này
// khoá để dời chữ qua lại giữa hai nơi không làm rơi mất cách gọi nào.
public class UxRolesTests
{
    [Theory]
    [InlineData("Hệ thống")]
    [InlineData("  hệ   thống ")]
    [InlineData("Ứng dụng")]
    [InlineData("Tự động")]
    [InlineData("System")]
    [InlineData("Scheduler")]
    [InlineData("")]
    [InlineData(null)]
    public void IsSystem_RecognisesTheApplicationItself(string? actor)
        => Assert.True(UxRoles.IsSystem(actor));

    [Theory]
    [InlineData("HRBP")]
    [InlineData("Nhân viên")]
    [InlineData("System Admin")]   // một người quản trị hệ thống là một vai thật
    public void IsSystem_KeepsRealRoles(string actor)
        => Assert.False(UxRoles.IsSystem(actor));
}
