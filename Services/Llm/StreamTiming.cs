namespace ICOGenerator.Services.Llm;

/// <summary>
/// Đo NHỊP của một lời gọi streaming: bao lâu mới nhận được byte đầu tiên (<see cref="FirstByteMs"/>), và
/// khoảng lặng dài nhất giữa hai lần nhận dữ liệu. Chỉ ĐO, không cắt gì — con số dùng để chọn ngưỡng cho một
/// deadline "stream im lặng quá lâu" sau này, thay vì đoán.
/// <para>
/// Vì sao cần: deadline duy nhất của một lời gọi là <c>Llm:RequestTimeoutSeconds</c> (tổng thời gian). Một
/// stream treo giữa chừng vì thế đốt TRỌN deadline đó rồi mới chết, và call log chỉ còn "timed out after
/// 1800s" — không nói được gateway không trả byte nào, hay trả được một đoạn rồi đứng im. Mặt khác Claude
/// mặc định không stream chữ của phần thinking (<c>display: omitted</c>), nên một lượt nghĩ lâu cũng là một
/// khoảng lặng hợp lệ; đặt ngưỡng cắt mà không đo trước là có nguy cơ cắt nhầm lượt đó.
/// </para>
/// <para>
/// Đi xuống tầng HTTP qua <see cref="AsyncLocal{T}"/> như <see cref="LlmCacheScope"/>: được tạo trong
/// <see cref="ModelCallLoggingChatClient"/> (nơi giữ đồng hồ của lời gọi và ghi log), còn chỗ thấy từng dòng
/// SSE — kể cả sự kiện <c>ping</c> không sinh ra update nào — là <see cref="AnthropicVertexChatClient"/>.
/// Client đó phải đọc <see cref="Current"/> NGAY ĐẦU iterator rồi giữ vào biến cục bộ: các lần
/// <c>MoveNextAsync</c> sau chạy trong execution context của người tiêu thụ stream, nơi giá trị này không còn.
/// Đường OpenAI không có chỗ móc vào từng dòng nên chỉ được đo theo update (middleware tự đánh dấu).
/// </para>
/// </summary>
internal sealed class StreamTiming
{
    private static readonly AsyncLocal<StreamTiming?> CurrentScope = new();

    /// <summary>Bộ đo của lời gọi streaming đang chạy trong execution context này; null ngoài lời gọi đó.</summary>
    public static StreamTiming? Current
    {
        get => CurrentScope.Value;
        set => CurrentScope.Value = value;
    }

    private readonly Func<long> _elapsedMs;
    private long _lastMs;
    private long _maxGapMs;

    /// <param name="elapsedMs">Đồng hồ của lời gọi, tính từ lúc bắt đầu gửi request.</param>
    public StreamTiming(Func<long> elapsedMs)
    {
        _elapsedMs = elapsedMs;
    }

    /// <summary>Mili-giây từ lúc gửi request tới lần nhận dữ liệu đầu tiên; null = chưa nhận được gì.</summary>
    public long? FirstByteMs { get; private set; }

    /// <summary>Vừa nhận được dữ liệu (một dòng SSE, hoặc một update với đường không đo được theo dòng).</summary>
    public void MarkActivity()
    {
        var now = _elapsedMs();
        if (FirstByteMs is null)
            FirstByteMs = now;
        else
            _maxGapMs = Math.Max(_maxGapMs, now - _lastMs);
        _lastMs = now;
    }

    /// <summary>
    /// Khoảng lặng dài nhất kể từ byte đầu tiên, TÍNH CẢ khoảng đang mở từ lần nhận cuối tới lúc gọi hàm này —
    /// lượt chết vì timeout giữa stream thì chính khoảng cuối đó là thủ phạm. Khoảng chờ trước byte đầu không
    /// tính (nó là <see cref="FirstByteMs"/>), TRỪ KHI không nhận được byte nào: khi đó cả lời gọi là một khoảng
    /// lặng, và trả nó ra để log phân biệt được "stream không nhận được gì" (<see cref="FirstByteMs"/> null, số
    /// này có) với "không stream / log cũ" (cả hai null).
    /// </summary>
    public long MaxGapMs()
    {
        var now = _elapsedMs();
        return FirstByteMs is null ? now : Math.Max(_maxGapMs, now - _lastMs);
    }

    /// <summary>Chép số đo vào kết quả. Gọi TRƯỚC khi dừng đồng hồ của lời gọi.</summary>
    public void ApplyTo(LlmCallResult result)
    {
        result.FirstByteMs = FirstByteMs;
        result.MaxStreamGapMs = MaxGapMs();
    }
}
