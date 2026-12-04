using ICOGenerator.Services.Llm;
using Xunit;

namespace ICOGenerator.Tests.Llm;

// Đồng hồ giả: mỗi phép đo đọc đúng mốc thời gian kế tiếp do test đặt, nên số đo kiểm được chính xác.
public class StreamTimingTests
{
    private static (StreamTiming Timing, Action<long> SetNow) Clock()
    {
        long now = 0;
        return (new StreamTiming(() => now), t => now = t);
    }

    [Fact]
    public void MeasuresFirstByte_AndLongestGapBetweenLines()
    {
        var (timing, setNow) = Clock();

        foreach (var t in new long[] { 100, 150, 400, 420 })
        {
            setNow(t);
            timing.MarkActivity();
        }
        setNow(450);

        Assert.Equal(100, timing.FirstByteMs);
        Assert.Equal(250, timing.MaxGapMs());
    }

    // Stream treo giữa chừng: khoảng lặng đang mở tới lúc lời gọi kết thúc mới là khoảng dài nhất.
    [Fact]
    public void CountsTheOpenGap_UntilTheCallEnds()
    {
        var (timing, setNow) = Clock();
        setNow(100);
        timing.MarkActivity();
        setNow(120);
        timing.MarkActivity();

        setNow(1_800_000);

        Assert.Equal(1_799_880, timing.MaxGapMs());
    }

    // Không nhận được byte nào: byte đầu null, khoảng lặng = cả lời gọi — để log phân biệt được với "không stream".
    [Fact]
    public void NoByteReceived_GapIsTheWholeCall()
    {
        var (timing, setNow) = Clock();
        setNow(1_800_006);

        var result = new LlmCallResult();
        timing.ApplyTo(result);

        Assert.Null(result.FirstByteMs);
        Assert.Equal(1_800_006, result.MaxStreamGapMs);
    }
}
