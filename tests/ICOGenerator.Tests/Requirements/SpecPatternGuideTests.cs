using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Requirements.Spec;
using ICOGenerator.Services.Requirements.Ux;
using Xunit;

namespace ICOGenerator.Tests.Requirements;

// Cách đặc tả từng dạng màn chỉ tới prompt spec khi bản thiết kế có dạng màn đó (SpecPatternGuide). Test chốt:
// (1) mỗi mục của template THẬT mang tên một giá trị UxPattern có thật — mục gõ sai tên thì không bao giờ được chọn
// và không ai thấy; (2) chỉ dạng có mặt được chọn, theo thứ tự template; (3) không có bản thiết kế ⇒ null.
public class SpecPatternGuideTests
{
    private const string Template = """
        <!-- ghi chú cho người sửa file, có cả ## wizard trong comment -->
        ## wizard
        Đặc tả wizard.

        ## calendar
        Đặc tả lịch,
        dòng hai.

        ## list-detail
        Đặc tả master-detail.
        """;

    [Fact]
    public void RealTemplate_HeadingsAreKnownPatterns()
    {
        var sections = SpecPatternGuide.Sections(ReadTemplate());

        Assert.NotEmpty(sections);
        foreach (var (pattern, _) in sections)
            Assert.Contains(pattern, UxPattern.All);
    }

    [Fact]
    public void Select_PicksOnlyPatternsInTheBlueprint_InTemplateOrder()
    {
        var guide = SpecPatternGuide.Select(Template, Blueprint(UxPattern.ListDetail, UxPattern.Wizard, UxPattern.List));

        Assert.Equal("- Đặc tả wizard.\n- Đặc tả master-detail.", guide);
    }

    [Fact]
    public void Select_JoinsMultiLineSections_AndIgnoresCommentedHeadings()
    {
        var guide = SpecPatternGuide.Select(Template, Blueprint(UxPattern.Calendar));

        Assert.Equal("- Đặc tả lịch, dòng hai.", guide);
    }

    [Fact]
    public void Select_WithoutBlueprint_OrWithoutMatchingPattern_ReturnsNull()
    {
        Assert.Null(SpecPatternGuide.Select(Template, null));
        Assert.Null(SpecPatternGuide.Select(Template, Blueprint(UxPattern.List, UxPattern.Dashboard)));
    }

    private static string Blueprint(params string[] patterns)
    {
        var bp = new UxBlueprint();
        foreach (var pattern in patterns)
            bp.Screens.Add(new UxScreen { Name = pattern, Pattern = pattern });
        return UxBlueprintBuilder.Serialize(bp);
    }

    private static string ReadTemplate()
    {
        var relative = SpecPatternGuide.TemplatePath.Replace('/', Path.DirectorySeparatorChar);
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "Prompts", relative);
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
        }
        throw new FileNotFoundException("Không tìm thấy " + SpecPatternGuide.TemplatePath);
    }
}
