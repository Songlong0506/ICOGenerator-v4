using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Poc;
using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Requirements.Spec;
using Xunit;

namespace ICOGenerator.Tests.Requirements;

// Phần tất định của việc viết §6 theo nhóm màn: chia nhóm đều, đọc khối của từng lượt (bỏ số model lỡ ghi, bỏ màn
// ngoài nhóm, heading sâu không thành màn ma), ghép vào §6 của bản khung với số do code đánh.
public class SpecScreenAssemblerTests
{
    [Theory]
    [InlineData(1, new[] { 1 })]
    [InlineData(3, new[] { 3 })]
    [InlineData(4, new[] { 2, 2 })]
    [InlineData(7, new[] { 3, 2, 2 })]
    [InlineData(10, new[] { 3, 3, 2, 2 })]
    [InlineData(12, new[] { 3, 3, 3, 3 })]
    public void PlanBatches_IsBalanced_AndKeepsOrder(int count, int[] sizes)
    {
        var screens = Enumerable.Range(1, count).Select(i => $"Screen {i}").ToList();

        var batches = SpecScreenAssembler.PlanBatches(screens);

        Assert.Equal(sizes, batches.Select(b => b.Count));
        Assert.Equal(screens, batches.SelectMany(b => b));
    }

    [Fact]
    public void ParseScreenBlocks_MatchesExpectedNames_AndDropsOthers()
    {
        const string markdown = "### 6.4. Approval Queue\n- Route: /approvals\n#### Filters\n- Status\n"
                                + "### Some Other Screen\n- lạc đề\n### **LOTO Board**\n- Route: /loto\n";

        var blocks = SpecScreenAssembler.ParseScreenBlocks(markdown, new[] { "Approval Queue", "LOTO Board" });

        Assert.Equal(new[] { "Approval Queue", "LOTO Board" }, blocks.Keys.OrderBy(k => k));
        Assert.Equal("- Route: /approvals\n**Filters**\n- Status", blocks["Approval Queue"]);
        Assert.Equal("- Route: /loto", blocks["LOTO Board"]);
    }

    [Fact]
    public void Assemble_ReplacesPlaceholder_NumbersInOrder_AndParsesAsScreens()
    {
        const string skeleton = "# AI Design Spec\n## 5. Navigation Structure\n(x)\n## 6. Screens To Generate\n(Hệ thống ghép đặc tả từng màn ở các lượt sau)\n"
                                + "## 6b. Permission Matrix\n(y)\n## 8. Business Rules\n- BR-1: z\n";

        var spec = SpecScreenAssembler.Assemble(skeleton, new[] { ("Permit List", "- Route: /permits"), ("LOTO Board", "- Route: /loto") });

        Assert.DoesNotContain("Hệ thống ghép", spec);
        Assert.Contains("## 6. Screens To Generate\n### 6.1. Permit List\n- Route: /permits\n\n### 6.2. LOTO Board\n- Route: /loto\n\n## 6b. Permission Matrix", spec);
        Assert.Equal(new[] { "Permit List", "LOTO Board" }, PocSpec.Parse(spec).Screens);
    }

    [Fact]
    public void Assemble_WithoutSection6_InsertsItBeforeTheNextSection()
    {
        var spec = SpecScreenAssembler.Assemble("# AI Design Spec\n## 3. MVP Scope\n- a\n## 7. UI/UX Direction\n- b", new[] { ("Permit List", "- x") });

        Assert.Contains("- a\n## 6. Screens To Generate\n### 6.1. Permit List\n- x\n\n## 7. UI/UX Direction", spec);
    }

    // Bản khung viết §10 trước khi có chi tiết từng màn ⇒ giả định cấp field của các lượt nhóm màn được nối vào đây,
    // bỏ điều đã có (kể cả nói bằng chữ khác) và bỏ dòng "- Không có".
    [Fact]
    public void AppendAssumptions_AddsNewOnes_DropsDuplicatesAndTheNoneLine()
    {
        const string spec = "# AI Design Spec\n## 9. Developer Instructions\n- x\n## 10. Assumptions\n- Không có\n";

        var result = SpecScreenAssembler.AppendAssumptions(spec, new[]
        {
            "- Ngày bắt đầu là bắt buộc khi tạo giấy phép",
            "Ngày bắt đầu là bắt buộc khi tạo giấy phép.",
            "Không có",
            "  ",
            "Nhà thầu chọn từ danh sách nhà thầu đã đăng ký, không gõ tay"
        });

        Assert.Equal(
            "# AI Design Spec\n## 9. Developer Instructions\n- x\n## 10. Assumptions\n"
            + "- Ngày bắt đầu là bắt buộc khi tạo giấy phép\n- Nhà thầu chọn từ danh sách nhà thầu đã đăng ký, không gõ tay\n",
            result);
    }

    [Fact]
    public void AppendAssumptions_KeepsSkeletonBullets_AndSkipsWhatTheSkeletonAlreadySays()
    {
        const string spec = "## 10. Assumptions\n- Đơn đã duyệt thì không sửa được nữa\n\n## 11. Extra\n- y\n";

        var result = SpecScreenAssembler.AppendAssumptions(spec, new[] { "Đơn đã duyệt thì không được sửa nữa", "Mã giấy phép do hệ thống tự sinh" });

        Assert.Equal("## 10. Assumptions\n- Đơn đã duyệt thì không sửa được nữa\n- Mã giấy phép do hệ thống tự sinh\n\n## 11. Extra\n- y\n", result);
        Assert.Equal(spec, SpecScreenAssembler.AppendAssumptions(spec, Array.Empty<string>()));
    }

    [Fact]
    public void AppendAssumptions_WithoutSection10_AddsItAtTheEnd()
        => Assert.Equal("## 9. Developer Instructions\n- x\n\n## 10. Assumptions\n- Mã giấy phép do hệ thống tự sinh\n",
            SpecScreenAssembler.AppendAssumptions("## 9. Developer Instructions\n- x", new[] { "Mã giấy phép do hệ thống tự sinh" }));
}
