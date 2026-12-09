using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Requirements;
using Xunit;

namespace ICOGenerator.Tests.Artifacts;

// Khuôn chữ mà code vừa ghi vào AI Design Spec vừa đọc lại. Mỗi ca khoá một cặp "chỗ ghi ↔ chỗ đọc": đổi chữ ở một
// đầu mà đầu kia không đổi theo thì không lỗi build nào báo, chỉ có cổng phía sau âm thầm đọc trượt.
public class AiDesignSpecFormatTests
{
    [Theory]
    [InlineData("## 6. Screens To Generate", "6")]
    [InlineData("## 6b. Permission Matrix", "6b")]
    [InlineData("  ## 10. Assumptions", "10")]
    [InlineData("### 6.1. Locker List", null)]
    [InlineData("- 6. không phải tiêu đề", null)]
    public void SectionNumber_ReadsTheNumberOfALevel2Heading(string line, string? expected)
        => Assert.Equal(expected, AiDesignSpecFormat.SectionNumber(line));

    [Theory]
    [InlineData("6b", true)]
    [InlineData("7", true)]
    [InlineData("10", true)]
    [InlineData("6", false)]
    [InlineData("5", false)]
    public void IsAfterScreens(string number, bool expected)
        => Assert.Equal(expected, AiDesignSpecFormat.IsAfterScreens(number));

    [Theory]
    [InlineData("## 6b. Ma trận phân quyền")]      // đúng số, tiêu đề tiếng Việt
    [InlineData("## 7. Permission Matrix")]         // đánh số lệch, đúng tên
    public void IsHeading_MatchesByNumberOrByTitle(string line)
        => Assert.True(AiDesignSpecFormat.IsHeading(line, AiDesignSpecFormat.PermissionsHeading));

    [Theory]
    [InlineData("## 5. Navigation Structure")]
    [InlineData("## 5. Cấu trúc điều hướng")]
    public void IsNavigationHeading_InEitherLanguage(string line)
        => Assert.True(AiDesignSpecFormat.IsNavigationHeading(line));

    // Dòng "Không có" mà PermissionSpecSection ghi phải được chính các bộ đọc nhận là giữ chỗ.
    [Fact]
    public void EmptyBulletWrittenBySystem_IsReadBackAsPlaceholder()
    {
        var section = PermissionSpecSection.Render(null);

        Assert.Contains(AiDesignSpecFormat.EmptyBullet, section);
        Assert.True(AiDesignSpecFormat.IsEmptyBullet(AiDesignSpecFormat.EmptyBullet[2..]));
        Assert.Empty(PocSpec.Parse(section).Roles);
    }

    [Theory]
    [InlineData("Không có")]
    [InlineData("không có.")]
    [InlineData("N/A")]
    [InlineData("none")]
    public void IsEmptyBullet_AcceptsEveryPlaceholderSpelling(string text)
        => Assert.True(AiDesignSpecFormat.IsEmptyBullet(text));

    [Fact]
    public void IsEmptyBullet_RejectsRealContent()
        => Assert.False(AiDesignSpecFormat.IsEmptyBullet("Không có quyền xoá JD đã duyệt"));

    // §10 có "- N/A" (trước đây chỉ "Không có" mới được nhận) ⇒ giả định mới thay chỗ dòng giữ chỗ.
    [Fact]
    public void AppendAssumptions_ReplacesAnyPlaceholderSpelling()
    {
        var spec = AiDesignSpecFormat.AssumptionsHeading + "\n- N/A\n";

        var result = SpecScreenAssembler.AppendAssumptions(spec, ["Mỗi nhân viên chỉ thuộc một phòng ban"]);

        Assert.DoesNotContain("N/A", result);
        Assert.Contains("- Mỗi nhân viên chỉ thuộc một phòng ban", result);
    }
}
