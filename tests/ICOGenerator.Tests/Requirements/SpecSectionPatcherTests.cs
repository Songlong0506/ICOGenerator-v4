using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Requirements;
using Xunit;
using ICOGenerator.Services.Poc;
using ICOGenerator.Services.Requirements.Spec;

namespace ICOGenerator.Tests.Requirements;

// Vòng sửa spec chỉ trả PHẦN CẦN THÊM; app ghép vào đúng mục. Thứ được giữ ở đây: phần thêm rơi vào cuối
// đúng mục (theo SỐ mục), parser spec đọc được nó, và phần không có chỗ thì bị bỏ chứ không nối bừa.
public class SpecSectionPatcherTests
{
    private const string Spec = """
        ## 6. Screens To Generate
        ### 6.1. Work Order List
        Danh sách lệnh.

        ## 6b. Permission Matrix
        - PM-1 (Work Order List): xem — Operator (của mình)

        ## 8. Business Rules
        - BR-1: Lệnh chỉ đóng khi xác nhận OK.

        ## 9. Out Of Scope
        - Không có
        """;

    private static SpecSectionAddition Add(string section, string markdown) => new() { Section = section, Markdown = markdown };

    [Fact]
    public void Apply_AppendsAtEndOfTheMatchingSection_SoTheSpecParserSeesIt()
    {
        var result = SpecSectionPatcher.Apply(Spec, new[]
        {
            Add("## 6. Screens To Generate", "### 6.2. PM Order List\nDanh sách lệnh PM."),
            Add("## 8. Business Rules", "- BR-2: Lệnh PM tạo trước hạn 7 ngày.")
        });

        Assert.Equal(2, result.Applied);
        var parsed = PocSpec.Parse(result.Spec);
        Assert.Equal(new[] { "Work Order List", "PM Order List" }, parsed.Screens);
        // Màn mới nằm TRONG § 6 (trước § 6b), quy tắc mới nằm trong § 8 (trước § 9).
        Assert.True(result.Spec.IndexOf("### 6.2.", StringComparison.Ordinal) < result.Spec.IndexOf("## 6b.", StringComparison.Ordinal));
        Assert.True(result.Spec.IndexOf("- BR-2", StringComparison.Ordinal) < result.Spec.IndexOf("## 9.", StringComparison.Ordinal));
    }

    [Fact]
    public void Apply_MatchesBySectionNumber_NotHeadingWording()
    {
        var result = SpecSectionPatcher.Apply(Spec, new[] { Add("## 8. Quy tắc nghiệp vụ", "- BR-2: X.") });

        Assert.Equal(1, result.Applied);
        Assert.Contains("- BR-1: Lệnh chỉ đóng khi xác nhận OK.\n\n- BR-2: X.", result.Spec);
    }

    [Fact]
    public void Apply_DistinguishesSubSectionLetter()
    {
        var result = SpecSectionPatcher.Apply(Spec, new[] { Add("## 6b. Permission Matrix", "- PM-2 (PM Order List): xem — Technician (của mình)") });

        Assert.Equal(1, result.Applied);
        Assert.True(result.Spec.IndexOf("- PM-2", StringComparison.Ordinal) < result.Spec.IndexOf("## 8.", StringComparison.Ordinal));
        Assert.True(result.Spec.IndexOf("- PM-2", StringComparison.Ordinal) > result.Spec.IndexOf("## 6b.", StringComparison.Ordinal));
    }

    [Fact]
    public void Apply_SkipsUnknownSectionsAndEmptyMarkdown_InsteadOfAppendingAnywhere()
    {
        var result = SpecSectionPatcher.Apply(Spec, new[]
        {
            Add("## 12. Không tồn tại", "- X"),
            Add("Không phải tiêu đề", "- Y"),
            Add("## 8. Business Rules", "   ")
        });

        Assert.Equal(0, result.Applied);
        Assert.Equal(3, result.Skipped);
        Assert.Equal(Spec.Replace("\r\n", "\n"), result.Spec);
    }

    // Quy tắc Brief mà một BR đã nói tới: gắn thành dòng thụt lề dưới đúng BR đó, không đẻ BR mới — parser vẫn
    // chỉ thấy MỘT rule, và rule kế tiếp vẫn nguyên.
    [Fact]
    public void Apply_BrTarget_AttachesNestedLineUnderThatRule()
    {
        const string spec = "## 8. Business Rules\n- BR-1: Lệnh chỉ đóng khi xác nhận OK.\n  - Ghi Closed By.\n- BR-2: Lệnh PM tạo trước hạn.\n\n## 9. Out Of Scope\n- Không có\n";

        var result = SpecSectionPatcher.Apply(spec, new[] { Add("BR-1", "- Không đóng được lệnh còn vật tư chưa trả") });

        Assert.Equal(1, result.Applied);
        Assert.Contains("  - Ghi Closed By.\n  - Không đóng được lệnh còn vật tư chưa trả\n- BR-2:", result.Spec);
        Assert.Equal(2, PocSpec.Parse(result.Spec).Rules.Count);
    }

    [Fact]
    public void Apply_UnknownBrTarget_IsSkipped()
    {
        var result = SpecSectionPatcher.Apply(Spec, new[] { Add("BR-9", "- X") });

        Assert.Equal(0, result.Applied);
        Assert.Equal(1, result.Skipped);
    }

    [Fact]
    public void Apply_LastSection_AppendsAtEndOfFile()
    {
        var result = SpecSectionPatcher.Apply(Spec, new[] { Add("## 9. Out Of Scope", "- Tích hợp SAP") });

        Assert.Equal(1, result.Applied);
        Assert.EndsWith("- Tích hợp SAP", result.Spec.TrimEnd());
    }
}
