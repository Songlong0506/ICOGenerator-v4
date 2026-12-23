using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Poc;
using Xunit;

namespace ICOGenerator.Tests.Artifacts;

// Khuôn dòng "PASS/FAIL <tên> — chi tiết": một nơi dựng, năm nơi đọc, và dòng được lưu nguyên văn trong lịch sử
// kiểm — nên chiều ghi ↔ đọc phải khớp nhau, và dòng cũ đã lưu vẫn phải đọc được.
public class PocCheckLineTests
{
    [Fact]
    public void FormatThenRead_RoundTrips()
    {
        var line = PocCheckLine.Format(false, "BR-3", "tổng trọng số 90%");

        Assert.Equal("FAIL BR-3 — tổng trọng số 90%", line);
        Assert.True(PocCheckLine.IsFail(line));
        Assert.False(PocCheckLine.IsPass(line));
        Assert.Equal("BR-3", PocCheckLine.Name(line));
        Assert.Equal("BR-3 — tổng trọng số 90%", PocCheckLine.Body(line));
    }

    [Fact]
    public void Format_WithoutDetail_HasNoSeparator()
    {
        var line = PocCheckLine.Format(true, "Duyệt JD", null);

        Assert.Equal("PASS Duyệt JD", line);
        Assert.Equal("Duyệt JD", PocCheckLine.Name(line));
    }

    // Rule không thể hiện trong demo là trạng thái THỨ BA: agent khai, hoặc PASS mà chi tiết tự nhận chưa làm.
    [Theory]
    [InlineData("SKIP", "chạy nền ban đêm", "SKIP")]
    [InlineData("PASS", "Seeded limits (no rule screen in demo)", "SKIP")]
    [InlineData("PASS", "button not designed", "SKIP")]
    [InlineData("PASS", "Employee has no button Approve", "PASS")]
    [InlineData("PASS", "expected 20.6, got 20.6", "PASS")]
    [InlineData("FAIL", "button not designed", "FAIL")]
    public void FormatRule_SeparatesNotDemonstratedFromPassed(string state, string detail, string expected)
    {
        var line = PocCheckLine.FormatRule(state, "BR-7", detail);

        Assert.StartsWith(expected + " BR-7", line);
        Assert.Equal(expected == "SKIP", PocCheckLine.IsSkip(line));
        Assert.Equal("BR-7", PocCheckLine.Name(line));
    }

    [Fact]
    public void ReadsLinesStoredBeforeTheHelperExisted()
    {
        const string stored = "  PASS Thu hồi tủ — trạng thái Need Clean";

        Assert.True(PocCheckLine.IsPass(stored));
        Assert.Equal("Thu hồi tủ", PocCheckLine.Name(stored));
    }
}
