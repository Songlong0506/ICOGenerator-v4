namespace ICOGenerator.Application.DebugInspection;

/// <summary>
/// Một "cửa sổ" của một đoạn văn bản dài (nội dung tài liệu, request/response của lời gọi model, file
/// workspace…) trả cho client MCP debug. Không cắt thì một <c>RequestJson</c> chứa ảnh base64 hay một
/// <c>poc-demo.html</c> vài trăm KB đổ thẳng vào context của Claude Code. Client đọc tiếp bằng cách gọi lại
/// với <c>offset = NextOffset</c> cho tới khi <c>NextOffset</c> là null.
/// </summary>
public sealed record DebugTextWindow(int TotalChars, int Offset, int ReturnedChars, int? NextOffset, string Text)
{
    public const int DefaultMaxChars = 20_000;
    public const int MaxMaxChars = 100_000;

    public static DebugTextWindow Create(string? text, int offset = 0, int maxChars = DefaultMaxChars)
    {
        text ??= string.Empty;
        maxChars = maxChars <= 0 ? DefaultMaxChars : Math.Min(maxChars, MaxMaxChars);
        offset = Math.Clamp(offset, 0, text.Length);

        var length = Math.Min(maxChars, text.Length - offset);
        var end = offset + length;
        return new DebugTextWindow(
            text.Length,
            offset,
            length,
            end < text.Length ? end : null,
            text.Substring(offset, length));
    }

    /// <summary>Bản rút gọn một dòng cho danh sách (preview), không phân trang.</summary>
    public static string Preview(string? text, int maxChars)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;
        return text.Length <= maxChars ? text : text[..maxChars] + $"… [+{text.Length - maxChars} chars]";
    }
}
