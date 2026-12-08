using ICOGenerator.Services.Builds;
using Xunit;

namespace ICOGenerator.Tests.Builds;

/// <summary>Dòng <c>BUILD: …</c> do cổng biên dịch GHI vào output, và đường bóc khối báo cáo ra khỏi output.</summary>
public class BuildVerdictParserTests
{
    [Theory]
    [InlineData(BuildVerdict.Pass, "BUILD: PASS")]
    [InlineData(BuildVerdict.Fail, "BUILD: FAIL")]
    [InlineData(BuildVerdict.Skipped, "BUILD: SKIPPED")]
    public void Format_Writes_The_Marker_Line(BuildVerdict verdict, string expected) =>
        Assert.Equal(expected, BuildVerdictParser.Format(verdict));

    // Chở tóm tắt bàn giao của bước Implementation qua một vòng sửa lỗi biên dịch thì phải BỎ khối báo
    // cáo cũ dính trong đó — một "BUILD: FAIL" lỗi thời nằm cạnh "BUILD: PASS" mới chỉ làm người đọc
    // (Tech Lead ở bước review) hoang mang.
    [Fact]
    public void StripReport_Keeps_The_Agent_Handoff_And_Drops_The_Gate_Block()
    {
        var output = $"""
            Stack: ASP.NET Core. Chạy bằng `dotnet run`.

            {BuildVerdictParser.ReportHeading}

            BUILD: FAIL

            error CS0103
            """;

        var stripped = BuildVerdictParser.StripReport(output);

        Assert.Equal("Stack: ASP.NET Core. Chạy bằng `dotnet run`.", stripped);
        Assert.DoesNotContain("BUILD:", stripped);
    }

    [Fact]
    public void StripReport_Leaves_An_Output_Without_A_Report_Untouched()
    {
        Assert.Equal("Đã sinh 12 file.", BuildVerdictParser.StripReport("Đã sinh 12 file.\n"));
        Assert.Equal(string.Empty, BuildVerdictParser.StripReport(null));
    }
}
