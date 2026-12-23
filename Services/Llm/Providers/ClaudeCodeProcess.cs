using ICOGenerator.Localization;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace ICOGenerator.Services.Llm.Providers;

/// <summary>
/// Một tiến trình <c>claude</c> cùng thư mục tạm của nó. Dùng chung cho lời gọi một phát
/// (<see cref="RunToEndAsync"/>) và phiên giữ sống (<see cref="SendAsync"/>).
/// </summary>
internal sealed class ClaudeCodeProcess : IClaudeCodeSession
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly Process _process;
    private readonly string _workDir;
    private readonly Task<string> _stderr;
    private int _disposed;

    private ClaudeCodeProcess(Process process, string workDir)
    {
        _process = process;
        _workDir = workDir;
        // Đọc stderr suốt đời tiến trình: phiên giữ sống mà để đầy bộ đệm stderr là CLI treo.
        _stderr = process.StandardError.ReadToEndAsync();
    }

    public static ClaudeCodeProcess Start(string? binary, ClaudeCodeInvocation invocation, IReadOnlyDictionary<string, string> environment)
    {
        if (binary is null)
            throw new InvalidOperationException(ClaudeCodeCli.MissingMessage);

        // Thư mục tạm RIÊNG cho mỗi tiến trình: chứa file system prompt (prompt nền của BA dài hơn giới hạn dòng
        // lệnh của Windows), và là cwd để CLI không nhặt CLAUDE.md/.claude của repo đang chạy app.
        var workDir = Path.Combine(Path.GetTempPath(), "icogen-claude-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        try
        {
            var systemFile = Path.Combine(workDir, "system.txt");
            File.WriteAllText(systemFile, invocation.SystemPrompt, Utf8NoBom);

            var start = new ProcessStartInfo(binary)
            {
                WorkingDirectory = workDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = Utf8NoBom,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var argument in invocation.Arguments)
                start.ArgumentList.Add(argument);
            start.ArgumentList.Add("--system-prompt-file");
            start.ArgumentList.Add(systemFile);
            ClaudeCodeCli.PrepareEnvironment(start.Environment, environment);

            var process = Process.Start(start)
                ?? throw new InvalidOperationException(Loc.T("ClaudeCodeCli.RunAsync", binary));
            return new ClaudeCodeProcess(process, workDir);
        }
        catch
        {
            TryDeleteWorkDir(workDir);
            throw;
        }
    }

    public async IAsyncEnumerable<string> RunToEndAsync(string stdinLine, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var kill = cancellationToken.Register(Kill);
        var delivered = await TryWriteAsync(stdinLine, close: true, cancellationToken).ConfigureAwait(false);

        while (await _process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            yield return line;

        await _process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        if (_process.ExitCode != 0 || !delivered)
            throw await ExitedError().ConfigureAwait(false);
    }

    public async IAsyncEnumerable<string> SendAsync(string stdinLine, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // Hủy (deadline của middleware, người dùng bấm dừng) ⇒ giết cả cây tiến trình, không để CLI chạy mồ côi.
        await using var kill = cancellationToken.Register(Kill);
        await TryWriteAsync(stdinLine, close: false, cancellationToken).ConfigureAwait(false);

        while (true)
        {
            var line = await _process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                // Tiến trình chết giữa lượt (lỗi của CLI vẫn được in thành một result trước khi thoát).
                await _process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                throw await ExitedError().ConfigureAwait(false);
            }

            yield return line;
            if (IsResult(line))
                yield break;
        }
    }

    // CLI thoát ngay lúc khởi động (sai tham số, chưa đăng nhập) thì ống stdin đã đóng và lệnh ghi ném "The pipe is being
    // closed" — câu đó che mất lý do thật nằm ở stdout/stderr. Nên không ném ở đây: người gọi đọc tiếp tới hết rồi báo
    // bằng ExitedError.
    private async Task<bool> TryWriteAsync(string line, bool close, CancellationToken cancellationToken)
    {
        try
        {
            await _process.StandardInput.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
            await _process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
            if (close)
                _process.StandardInput.Close();
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    // Dòng kết thúc một lượt của CLI: {"type":"result",…}. Dò rẻ trước khi parse.
    internal static bool IsResult(string line) =>
        line.StartsWith('{') && line.Contains("\"type\":\"result\"", StringComparison.Ordinal);

    private async Task<Exception> ExitedError()
    {
        var error = (await _stderr.ConfigureAwait(false)).Trim();
        return new InvalidOperationException(
            Loc.T("ClaudeCodeCli.RunAsync.2", _process.ExitCode, (error.Length > 0 ? " " + error : string.Empty)));
    }

    private void Kill()
    {
        try
        {
            if (!_process.HasExited)
                _process.Kill(entireProcessTree: true);
        }
        catch (Exception) { /* đã thoát */ }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;
        Kill();
        _process.Dispose();
        TryDeleteWorkDir(_workDir);
    }

    private static void TryDeleteWorkDir(string workDir)
    {
        try { Directory.Delete(workDir, recursive: true); }
        catch (Exception) { /* file tạm, hệ điều hành tự dọn */ }
    }
}
