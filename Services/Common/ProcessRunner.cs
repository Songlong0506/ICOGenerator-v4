using System.Diagnostics;
using System.Text;

namespace ICOGenerator.Services.Common;

/// <summary>
/// Chỗ DUY NHẤT tự chạy một tiến trình ngoài và gom output của nó. Trước đây <c>GitCli</c>,
/// <c>ProcessProbe</c> và <c>CommandTools</c> mỗi nơi tự dựng <see cref="ProcessStartInfo"/> rồi tự đọc
/// stdout/stderr, và đã lệch nhau: <c>GitCli</c> không có timeout và đọc HẾT stdout rồi mới đọc stderr —
/// một lệnh git treo mạng sẽ treo luôn task seed repo, còn stderr đầy buffer thì tiến trình con kẹt vì không
/// ai đọc.
/// <para>
/// Lớp này chỉ lo phần "chạy cho an toàn": ép redirect + không qua shell của OS, tắt prompt nhập mật khẩu của
/// git, đọc SONG SONG hai luồng có trần độ dài (vẫn rút hết phần thừa để tiến trình con không kẹt), timeout,
/// và kill CẢ CÂY tiến trình khi hết giờ hoặc bị huỷ. Ai được chạy lệnh gì (allowlist, chặn toán tử shell)
/// vẫn là việc của phía gọi — xem <c>CommandTools</c>.
/// </para>
/// </summary>
public static class ProcessRunner
{
    /// <summary>Trần ký tự giữ lại cho MỖI luồng (stdout, stderr) — chặn một lệnh chạy loạn làm tràn bộ nhớ.</summary>
    public const int DefaultMaxOutputChars = 100_000;

    /// <summary>Dòng nối vào cuối luồng đã bị cắt bớt.</summary>
    public const string TruncatedMarker = "\n…[output truncated]";

    /// <param name="Started">false = <see cref="Process.Start(ProcessStartInfo)"/> trả null.</param>
    /// <param name="TimedOut">true = hết <c>timeout</c>, tiến trình đã bị kill; output khi đó rỗng.</param>
    public sealed record Result(bool Started, bool TimedOut, int ExitCode, string StandardOutput, string StandardError)
    {
        /// <summary>Có stderr thì lấy stderr, không thì stdout — cách các lệnh git/probe vẫn báo kết quả.</summary>
        public string ErrorOrOutput => string.IsNullOrWhiteSpace(StandardError) ? StandardOutput : StandardError;
    }

    /// <summary>
    /// Chạy <paramref name="psi"/> tới khi xong, hết <paramref name="timeout"/>, hoặc
    /// <paramref name="cancellationToken"/> bị huỷ. Huỷ ⇒ kill cây tiến trình rồi ném
    /// <see cref="OperationCanceledException"/> (để run bị coi là gián đoạn, không phải một lệnh hết giờ);
    /// hết giờ ⇒ kill rồi trả <see cref="Result.TimedOut"/> = true. Lỗi khởi chạy (không có file thực thi)
    /// vẫn ném ra như <see cref="Process.Start(ProcessStartInfo)"/> — phía gọi tự quyết cách báo.
    /// </summary>
    public static async Task<Result> RunAsync(
        ProcessStartInfo psi, TimeSpan timeout, CancellationToken cancellationToken,
        int maxOutputChars = DefaultMaxOutputChars)
    {
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        // Không có TTY nào để người dùng gõ mật khẩu: git gặp remote HTTPS thiếu credential sẽ NGỒI CHỜ tới
        // khi chạm timeout rồi bị kill — một lỗi cấu hình biến thành "timeout" không nói được gì. Tắt prompt để
        // git fail NGAY với đúng lý do ("could not read Username").
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";

        using var process = Process.Start(psi);
        if (process is null)
            return new Result(false, false, -1, string.Empty, string.Empty);

        // Đọc hai luồng song song NGAY khi tiến trình chạy: đọc tuần tự thì luồng kia đầy pipe và con kẹt.
        var stdout = ReadCappedAsync(process.StandardOutput, maxOutputChars);
        var stderr = ReadCappedAsync(process.StandardError, maxOutputChars);

        using var deadline = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try
        {
            await process.WaitForExitAsync(linked.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* đã thoát */ }
            cancellationToken.ThrowIfCancellationRequested();
            return new Result(true, true, -1, string.Empty, string.Empty);
        }

        return new Result(true, false, process.ExitCode, await stdout, await stderr);
    }

    private static async Task<string> ReadCappedAsync(StreamReader reader, int maxChars)
    {
        var buffer = new char[8192];
        var sb = new StringBuilder();
        var truncated = false;
        int read;
        while ((read = await reader.ReadAsync(buffer, 0, buffer.Length)) > 0)
        {
            if (sb.Length >= maxChars) { truncated = true; continue; } // vẫn rút hết, chỉ thôi giữ lại
            var remaining = maxChars - sb.Length;
            sb.Append(buffer, 0, Math.Min(read, remaining));
            if (read > remaining) truncated = true;
        }
        if (truncated) sb.Append(TruncatedMarker);
        return sb.ToString();
    }
}
