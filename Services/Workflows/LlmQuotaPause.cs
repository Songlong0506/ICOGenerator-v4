using System.Text.RegularExpressions;

namespace ICOGenerator.Services.Workflows;

/// <summary>
/// Lỗi "hết hạn mức gọi model" (HTTP 429) khác mọi lỗi còn lại của một task: không có gì hỏng, chỉ phải ĐỢI, và nhà
/// cung cấp thường nói luôn đợi tới mấy giờ ("resets 2:30pm"). Đánh Failed thì một bước đã chạy nửa tiếng nằm chờ tới
/// khi có người mở màn hình bấm Resume.
/// </summary>
public static class LlmQuotaPause
{
    /// <summary>Số lần đợi tối đa của một task — quá đó thì là hạn mức thật sự không đủ, để người vận hành quyết.</summary>
    public const int MaxPauses = 6;

    private static readonly TimeSpan DefaultWait = TimeSpan.FromMinutes(5);
    // Mốc xa hơn (hạn mức tuần/tháng) thì báo lỗi ngay thay vì để run treo im lặng cả ngày.
    private static readonly TimeSpan MaxWait = TimeSpan.FromHours(6);

    // Con số 429 đứng trơ không nói lên gì ("ở dòng 429", "429 bản ghi"): phải là MÃ HTTP, tức có chữ đi kèm.
    private static readonly Regex Quota = new(
        @"\b(?:HTTP(?:/[\d.]+)?|status(?:\s*code)?|error(?:\s*code)?|indicate success)[""']?\s*[:=(]?\s*429\b|TooManyRequests|Too Many Requests",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ResetClock = new(
        @"resets?\s+(?:at\s+)?(\d{1,2})(?::(\d{2}))?\s*(am|pm)(?:\s*\(([A-Za-z_]+/[A-Za-z_/]+|UTC)\))?", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Như bản nhận chuỗi, đọc CÂU BÁO LỖI của cả chuỗi inner exception. Cố ý không đọc <c>error.ToString()</c>: nó kèm
    /// stack trace, nơi tên file và số dòng có thể tình cờ giống một mã lỗi.
    /// </summary>
    public static TimeSpan? WaitFor(Exception error, DateTimeOffset now)
    {
        var messages = new List<string>();
        for (var current = error; current != null; current = current.InnerException)
            messages.Add(current.Message);
        return WaitFor(string.Join("\n", messages), now);
    }

    /// <summary>Phải đợi bao lâu trước khi chạy tiếp; null = không phải lỗi hạn mức, hoặc phải đợi quá lâu.</summary>
    public static TimeSpan? WaitFor(string? error, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(error) || !Quota.IsMatch(error))
            return null;

        var match = ResetClock.Match(error);
        if (!match.Success)
            return DefaultWait;

        // Không ghi múi giờ ⇒ hiểu theo giờ máy chủ, cùng nơi với nhà cung cấp chạy cục bộ (Claude CLI).
        if (match.Groups[4].Success && TimeZoneInfo.TryFindSystemTimeZoneById(match.Groups[4].Value, out var zone))
            now = TimeZoneInfo.ConvertTime(now, zone);

        var hour = int.Parse(match.Groups[1].Value) % 12 + (match.Groups[3].Value.StartsWith("p", StringComparison.OrdinalIgnoreCase) ? 12 : 0);
        var minute = match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : 0;
        var wait = new TimeSpan(hour, minute, 0) - now.TimeOfDay;
        // Mốc vừa qua vài phút là đồng hồ hai bên lệch nhau, không phải ngày mai.
        if (wait < TimeSpan.FromMinutes(-10))
            wait += TimeSpan.FromDays(1);

        wait = (wait < TimeSpan.Zero ? TimeSpan.Zero : wait) + TimeSpan.FromMinutes(1);
        return wait <= MaxWait ? wait : null;
    }
}
