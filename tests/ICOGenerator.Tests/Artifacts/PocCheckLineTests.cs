using ICOGenerator.Services.Artifacts;
using Xunit;
using ICOGenerator.Services.Poc;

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

    [Fact]
    public void ReadsLinesStoredBeforeTheHelperExisted()
    {
        const string stored = "  PASS Thu hồi tủ — trạng thái Need Clean";

        Assert.True(PocCheckLine.IsPass(stored));
        Assert.Equal("Thu hồi tủ", PocCheckLine.Name(stored));
    }
}
