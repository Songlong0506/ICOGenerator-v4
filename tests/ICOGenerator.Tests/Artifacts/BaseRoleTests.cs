using System.Text.RegularExpressions;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Poc;
using Xunit;

namespace ICOGenerator.Tests.Artifacts;

// VAI NỀN (Employee) sống ở BA chỗ cùng một danh sách tên: BaseRole.cs (bảng phân quyền + audit), mảng
// BASE_ROLES của shell POC (roleAllows — thứ người xem demo thật sự thấy) và mảng BASE_ROLES trong lượt đổi
// vai của PocRuntimeChecker. Lệch một chỗ là shell cho mở màn mà cổng tự kiểm báo "sidebar trống", hoặc
// ngược lại — nên test này giữ ba danh sách là một.
public class BaseRoleTests
{
    [Theory]
    [InlineData("Employee", true)]
    [InlineData("  employees ", true)]
    [InlineData("Nhân  viên", true)]
    [InlineData("Manager", false)]
    [InlineData("Employee Manager", false)]
    [InlineData(null, false)]
    public void Is_MatchesTheBaseRoleLoosely(string? role, bool expected)
        => Assert.Equal(expected, BaseRole.Is(role));

    [Fact]
    public void Allows_OpensABaseRoleItemToEveryRole()
    {
        Assert.True(PocRole.Allows(["Employee"], "HR"));
        Assert.True(PocRole.Allows([], "HR"));
        Assert.True(PocRole.Allows(["Manager", "HR"], "hr"));
        Assert.False(PocRole.Allows(["Manager"], "HR"));
    }

    [Theory]
    [InlineData("Prompts/Design/poc-shell/scripts/roles.js")]
    [InlineData("Services/Poc/PlaywrightPocRuntimeChecker.cs")]
    public void ShellAndRuntimeCheckerCarryTheSameBaseRoleList(string relativePath)
    {
        var source = File.ReadAllText(RepoFile(relativePath));

        var match = Regex.Match(source, @"BASE_ROLES\s*=\s*\[([^\]]*)\]");
        Assert.True(match.Success, $"{relativePath} không còn mảng BASE_ROLES");
        var keys = Regex.Matches(match.Groups[1].Value, "'([^']*)'").Select(m => m.Groups[1].Value).ToArray();

        Assert.Equal(BaseRole.Keys, keys);
    }

    private static string RepoFile(string relativePath)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, relativePath);
            if (File.Exists(candidate))
                return candidate;
        }

        throw new FileNotFoundException("Không tìm thấy " + relativePath + " từ " + AppContext.BaseDirectory);
    }
}
