using ICOGenerator.Contracts.Requirements;
using Microsoft.Playwright;
using ICOGenerator.Services.Common;

namespace ICOGenerator.Services.Poc;

/// <summary>
/// Kiểm tra RUNTIME của poc-demo.html — tầng mà <see cref="PocAudit"/> (scan chuỗi) không với tới:
/// một TypeError trong script nghiệp vụ làm chết toàn bộ tương tác nhưng audit tĩnh vẫn "OK".
/// Mở file trong Chromium headless, đi qua TỪNG màn hình bằng chính pocNavigate của shell, gom lỗi
/// JS (pageerror + console error), và chạy window.pocSelfTest() — bộ assertion mỗi Business Rule mà
/// prompt POC yêu cầu agent tự sinh — để rule fail thành ISSUE cụ thể thay vì lời tự khai.
/// <para>
/// <c>captureScreenshots</c> = true còn chụp ảnh TỪNG màn hình để tầng Visual QA (vision
/// model) chấm bố cục/dữ liệu mẫu — thứ mà cả scan chuỗi lẫn self-test đều "mù" (màn hình trống trơn,
/// layout vỡ vẫn pass). Chỉ bật khi có agent UI/UX vision để không chụp phí.
/// </para>
/// </summary>
/// <summary>
/// Dòng lỗi JS của tầng runtime: <c>[màn hình] Lỗi JS: …</c> / <c>[màn hình] console.error: …</c>. Một chỗ cho
/// cả chỗ ghi (<see cref="PlaywrightPocRuntimeChecker"/>) lẫn chỗ đọc (<see cref="Poc.PocUatGate"/>).
/// </summary>
public static class PocJsErrors
{
    /// <summary>Nhãn "màn hình" của lỗi bắn ra ngay lần mở bản demo, trước khi bấm gì.</summary>
    public const string PageLoadScreen = "(tải trang)";

    /// <summary>Nhãn dòng của lỗi JS chưa bắt (pageerror). Dòng đã lưu trong lịch sử audit mang đúng chữ này.</summary>
    public const string UncaughtTag = "Lỗi JS:";

    /// <summary>Nhãn dòng của một lời gọi <c>console.error</c> trong bản demo.</summary>
    public const string ConsoleErrorTag = "console.error:";

    /// <summary>Dòng lỗi đúng khuôn mà <see cref="IsPageLoadError"/> / <see cref="WithoutScreen"/> đọc lại.</summary>
    public static string Line(string screen, string tag, string message) => $"[{screen}] {tag} {message}";

    /// <summary>
    /// Lỗi JS ngay lúc tải trang: thường là script chết giữa chừng ở lần render đầu, nên mọi màn dựng sau
    /// chỗ đó trống hoặc sai — loại lỗi người mở demo gặp đầu tiên.
    /// </summary>
    public static bool IsPageLoadError(string issue) =>
        issue.StartsWith($"[{PageLoadScreen}] ", StringComparison.Ordinal)
        && (issue.Contains("] " + UncaughtTag, StringComparison.Ordinal) || issue.Contains("] " + ConsoleErrorTag, StringComparison.Ordinal));

    /// <summary>
    /// Phần lỗi KHÔNG kèm nhãn màn hình. Lượt lái UAT tải lại trang ở mỗi kịch bản, nên cùng một lỗi lúc tải
    /// trang được ghi lại dưới nhãn "[UAT: …]" của từng kịch bản — chống trùng theo chuỗi đầy đủ không gộp
    /// được, và một lỗi thành hàng chục dòng (badge "Automated checks" thổi phồng).
    /// </summary>
    public static string WithoutScreen(string issue)
    {
        var end = issue.StartsWith('[') ? issue.IndexOf("] ", StringComparison.Ordinal) : -1;
        return end < 0 ? issue : issue[(end + 2)..];
    }
}
