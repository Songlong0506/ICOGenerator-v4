using System.ComponentModel;
using System.Diagnostics;
using ICOGenerator.Services.Common;

namespace ICOGenerator.Services.Diagnostics;

/// <summary>
/// Chạy một lệnh CỐ ĐỊNH do chính code kiểm tra đặt ra (<c>git --version</c>, <c>dotnet --list-sdks</c>…) và
/// lấy output. Không có đầu vào nào từ người dùng hay model ⇒ không cần allowlist; đối số vẫn đi qua
/// <see cref="ProcessStartInfo.ArgumentList"/>.
/// </summary>
public static class ProcessProbe
{
    /// <param name="Started">false = không khởi chạy được (không có trong PATH của tài khoản chạy app).</param>
    public sealed record Result(bool Started, int ExitCode, string Output);

    public static async Task<Result> RunAsync(
        string fileName, IReadOnlyList<string> args, CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        var psi = new ProcessStartInfo { FileName = fileName };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        ProcessRunner.Result result;
        try
        {
            result = await ProcessRunner.RunAsync(psi, timeout ?? TimeSpan.FromSeconds(20), cancellationToken);
        }
        catch (Win32Exception ex)
        {
            return new Result(false, -1, ex.Message);
        }

        if (!result.Started)
            return new Result(false, -1, string.Empty);
        if (result.TimedOut)
            return new Result(true, -1, "timeout");

        var output = result.StandardOutput.Trim();
        return new Result(true, result.ExitCode, output.Length > 0 ? output : result.StandardError.Trim());
    }

    /// <summary>
    /// Lệnh kiểu <c>npm</c> trên Windows là <c>npm.cmd</c> — <see cref="Process.Start(ProcessStartInfo)"/> không
    /// tự thêm <c>.cmd</c>, nên phải đi qua <c>cmd.exe /c</c> (giống tool <c>RunCommand</c> của agent).
    /// </summary>
    public static Task<Result> RunShimAsync(string command, IReadOnlyList<string> args, CancellationToken cancellationToken)
        => OperatingSystem.IsWindows()
            ? RunAsync("cmd.exe", ["/c", command, .. args], cancellationToken)
            : RunAsync(command, args, cancellationToken);
}
