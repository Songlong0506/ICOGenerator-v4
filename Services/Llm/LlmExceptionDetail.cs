using System.ClientModel;
using System.Net.Sockets;
using System.Net;
using System.Text.RegularExpressions;
using ICOGenerator.Services.Common;

namespace ICOGenerator.Services.Llm;

/// <summary>
/// Đọc ra NGUYÊN NHÂN THẬT của một lời gọi model hỏng, từ đống exception mà SDK gói lại.
///
/// Vì sao cần một chỗ riêng: lỗi mạng đi tới tay người dùng dưới dạng vô dụng nhất có thể —
/// <c>"Retry failed after 4 tries. (An error occurred while sending the request.) (…) (…) (…)"</c>. Cả bốn
/// vế đó chỉ là thông điệp CHUNG của <see cref="HttpRequestException"/>; thứ nói được chuyện gì đã xảy ra
/// (kết nối bị bên kia đóng, TLS không bắt tay được, DNS hỏng, proxy từ chối) nằm ở <c>InnerException</c>
/// mà không ai in ra. Không có nó thì mọi lỗi mạng trông giống hệt nhau và không thể chẩn đoán:
/// người dùng chỉ biết "AI thất bại", còn người sửa thì đoán mò.
///
/// <see cref="Describe"/> nối chuỗi nguyên nhân lại thành MỘT dòng đọc được, để nó lên thẳng bong bóng ⚠️
/// trong chat và cột lỗi của call log — hai chỗ người ta thực sự nhìn khi có sự cố.
/// </summary>
internal static class LlmExceptionDetail
{
    private const int MaxLength = 600;

    /// <summary>
    /// Một dòng "nguyên nhân nối nguyên nhân": thông điệp lớp ngoài rồi tới từng lớp trong, bỏ các lớp lặp
    /// lại chính nó. Chính sách retry gói 4 lần thử giống hệt nhau vào một <see cref="AggregateException"/>
    /// nên chỉ đi theo NHÁNH ĐẦU — bốn bản sao của cùng một lỗi không nói thêm được gì.
    /// </summary>
    public static string Describe(Exception ex)
    {
        var parts = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var current = (Exception?)ex;

        while (current != null && parts.Count < 5)
        {
            var message = HeadMessageOf(current);
            if (!string.IsNullOrEmpty(message) && seen.Add(message))
            {
                // Tên kiểu đi kèm từ lớp thứ hai trở đi: "An existing connection was forcibly closed" mà
                // không biết đó là SocketException hay IOException thì vẫn còn mơ hồ.
                parts.Add(parts.Count == 0 ? message : $"{current.GetType().Name}: {message}");
            }

            current = current is AggregateException aggregate && aggregate.InnerExceptions.Count > 0
                ? aggregate.Flatten().InnerExceptions[0]
                : current.InnerException;
        }

        var text = string.Join(" → ", parts);
        return TextClip.Ellipsize(text, MaxLength);
    }

    /// <summary>
    /// Thông điệp RIÊNG của một lớp exception. Với <see cref="AggregateException"/> phải cắt bỏ phần đuôi,
    /// vì .NET tự dán nguyên văn từng exception con vào <c>Message</c> theo dạng
    /// <c>"&lt;câu gốc&gt; (con 1) (con 2) …"</c> — chính là thứ biến một lỗi mạng thành bốn dòng y hệt nhau
    /// trên màn hình. Các lớp con vẫn được in, nhưng ở dạng có tên kiểu và không lặp. Cắt bằng cách so
    /// ĐÚNG chuỗi của các exception con (từ cuối lên) chứ không dò dấu ngoặc: câu gốc hoàn toàn có thể có
    /// dấu ngoặc của riêng nó.
    /// </summary>
    private static string HeadMessageOf(Exception ex)
    {
        var text = (ex.Message ?? string.Empty).Trim();
        if (ex is not AggregateException aggregate)
            return text;

        foreach (var inner in aggregate.InnerExceptions.Reverse())
        {
            var suffix = $" ({inner.Message})";
            if (text.EndsWith(suffix, StringComparison.Ordinal))
                text = text[..^suffix.Length];
        }
        return text;
    }

    private static readonly Regex HtmlMarker = new(@"<\s*(!doctype\s+html|html|head|body)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex HtmlNoise = new(@"<\s*(style|script|head)\b[^>]*>.*?<\s*/\s*\1\s*>|<!--.*?-->", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex HtmlTitle = new(@"<\s*title\b[^>]*>(.*?)<\s*/\s*title\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex HtmlBlockBreak = new(@"<\s*(br|/p|/div|/h[1-6]|/li|/tr|/title)\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex HtmlTag = new(@"<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex InlineSpaces = new(@"[ \t\f\v]+", RegexOptions.Compiled);
    private static readonly Regex BlankLines = new(@"\s*\n\s*", RegexOptions.Compiled);

    /// <summary>
    /// Biến thông điệp lỗi có dính TRANG HTML (gateway/proxy/WAF trả 403 dạng trang web thay vì JSON) thành chữ
    /// đọc được: bỏ &lt;style&gt;/&lt;script&gt;/&lt;head&gt;, bỏ thẻ, giải mã entity, gom khoảng trắng — giữ
    /// &lt;title&gt; lên đầu. Không làm vậy thì phần chi tiết bị cắt độ dài chỉ còn toàn CSS, câu báo lỗi thật
    /// của gateway nằm phía sau không bao giờ tới mắt người dùng. Văn bản không phải HTML trả về nguyên vẹn.
    /// </summary>
    public static string ToReadableText(string text)
    {
        var match = HtmlMarker.Match(text);
        if (!match.Success)
            return text;

        var prefix = text[..match.Index].Trim();
        var html = text[match.Index..];
        var title = HtmlTitle.Match(html) is { Success: true } t ? WebUtility.HtmlDecode(t.Groups[1].Value).Trim() : null;

        var body = HtmlNoise.Replace(html, " ");
        body = HtmlBlockBreak.Replace(body, "\n");
        body = WebUtility.HtmlDecode(HtmlTag.Replace(body, " "));
        body = BlankLines.Replace(InlineSpaces.Replace(body, " "), "\n").Trim();

        var parts = new List<string>();
        if (prefix.Length > 0) parts.Add(prefix);
        if (!string.IsNullOrEmpty(title) && !body.StartsWith(title, StringComparison.Ordinal)) parts.Add(title);
        if (body.Length > 0) parts.Add(body);
        return string.Join("\n", parts);
    }

    /// <summary>
    /// Nguyên nhân đầu tiên trong chuỗi mà app biết cách diễn giải. Lỗi mạng thường bị SDK gói lại sau vài
    /// lần retry nên phải đi xuống; dừng ngay khi gặp một loại đã biết.
    /// </summary>
    public static Exception Unwrap(Exception ex)
    {
        while (true)
        {
            if (ex is ClientResultException { Status: > 0 } or OperationCanceledException
                or HttpRequestException or SocketException)
                return ex;

            var inner = ex is AggregateException aggregate && aggregate.InnerExceptions.Count > 0
                ? aggregate.Flatten().InnerExceptions[0]
                : ex.InnerException;
            if (inner is null)
                return ex;

            ex = inner;
        }
    }

    /// <summary>
    /// Lời gọi chết ở tầng TRUYỀN TẢI (request không tới được endpoint) chứ không phải endpoint trả lỗi.
    /// Nhận theo HỌ exception chứ không so chuỗi — thông điệp thay đổi theo hệ điều hành và theo lớp nào
    /// bắt được lỗi trước, còn kiểu thì không. Phải đi hết cây vì chính sách retry của System.ClientModel
    /// gói các lần thử vào một <see cref="AggregateException"/>.
    /// </summary>
    public static bool IsTransportFailure(Exception ex) => ex switch
    {
        HttpRequestException or SocketException or IOException => true,
        AggregateException aggregate => aggregate.InnerExceptions.Any(IsTransportFailure),
        _ => ex.InnerException is { } inner && IsTransportFailure(inner),
    };

    /// <summary>
    /// Bên kia NHẬN request rồi đóng kết nối trước khi trả xong phản hồi
    /// (<c>HttpIOException: The response ended prematurely</c>) — khác hẳn ca không kết nối được: đường dây
    /// thông, chỉ là lời gọi này bị cắt giữa chừng, gần như luôn vì gateway/proxy đứng trước endpoint chặn lời
    /// gọi chạy quá lâu. Nhận theo <see cref="HttpRequestError.ResponseEnded"/> chứ không so chuỗi.
    /// </summary>
    public static bool IsResponseCutOff(Exception ex) => ex switch
    {
        HttpIOException { HttpRequestError: HttpRequestError.ResponseEnded } => true,
        HttpRequestException { HttpRequestError: HttpRequestError.ResponseEnded } => true,
        AggregateException aggregate => aggregate.InnerExceptions.Any(IsResponseCutOff),
        _ => ex.InnerException is { } inner && IsResponseCutOff(inner),
    };

    /// <summary>
    /// Bị cắt TRƯỚC khi có header phản hồi: <see cref="HttpClient"/> gói mọi lỗi của khâu gửi-và-chờ-header vào
    /// <see cref="HttpRequestException"/> ("An error occurred while sending the request"), còn lỗi khi đang đọc
    /// thân phản hồi (giữa luồng stream) thì ném thẳng <see cref="HttpIOException"/> không bọc. Phân biệt được
    /// là quan trọng: lời gọi đi dạng stream mà vẫn không có nổi header nghĩa là gateway giữ cả phản hồi lại tới
    /// khi model trả lời xong — khi đó stream không cứu được gì.
    /// </summary>
    public static bool IsCutOffBeforeHeaders(Exception ex) => ex switch
    {
        HttpRequestException request => IsResponseCutOff(request),
        AggregateException aggregate => aggregate.InnerExceptions.Any(IsCutOffBeforeHeaders),
        _ => ex.InnerException is { } inner && IsCutOffBeforeHeaders(inner),
    };

    /// <summary>
    /// Lời gọi chết ở PROXY chứ không ở endpoint: proxy nhận được request nhưng từ chối mở tunnel (503 khi
    /// proxy sập/quá tải, 407 khi thiếu xác thực). Phân biệt được chuyện này là quan trọng vì triệu chứng
    /// nhìn y hệt "endpoint không chạy", trong khi việc phải làm thì ngược nhau hoàn toàn — người dùng sẽ
    /// đi soi endpoint và ApiKey của một endpoint hoàn toàn khỏe mạnh. Nhận theo
    /// <see cref="HttpRequestError.ProxyTunnelError"/> chứ không so chuỗi, và đi hết cây vì lỗi này nằm
    /// dưới vài lớp bọc của chính sách retry.
    /// </summary>
    public static bool IsProxyFailure(Exception ex) => ex switch
    {
        HttpRequestException { HttpRequestError: HttpRequestError.ProxyTunnelError } => true,
        AggregateException aggregate => aggregate.InnerExceptions.Any(IsProxyFailure),
        _ => ex.InnerException is { } inner && IsProxyFailure(inner),
    };
}
