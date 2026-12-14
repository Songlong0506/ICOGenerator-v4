using System.Diagnostics;
using ICOGenerator.Services.Common;
using Xunit;

namespace ICOGenerator.Tests.Common;

// ProcessRunner là chỗ duy nhất tự chạy tiến trình ngoài (GitCli, ProcessProbe, CommandTools đều đi qua nó).
// Ba hành vi phải giữ: hết giờ thì kill và báo TimedOut thay vì treo; huỷ từ phía gọi thì ném
// OperationCanceledException; output vượt trần thì cắt và đánh dấu. Dùng git vì máy chạy test đã cần git
// (GitHandoffEndToEndTests) và lệnh chạy giống nhau trên Windows lẫn Linux.
public class ProcessRunnerTests
{
    // `git hash-object --stdin` đọc stdin tới EOF; stdin được redirect mà không bao giờ đóng ⇒ lệnh treo
    // vô hạn, đúng ca GitCli từng gặp với remote không trả lời.
    private static ProcessStartInfo HangingGit()
    {
        var psi = new ProcessStartInfo { FileName = "git", RedirectStandardInput = true };
        psi.ArgumentList.Add("hash-object");
        psi.ArgumentList.Add("--stdin");
        return psi;
    }

    [Fact]
    public async Task RunAsync_CompletesAndReturnsOutput()
    {
        var psi = new ProcessStartInfo { FileName = "git" };
        psi.ArgumentList.Add("--version");

        var result = await ProcessRunner.RunAsync(psi, TimeSpan.FromSeconds(30), CancellationToken.None);

        Assert.True(result.Started);
        Assert.False(result.TimedOut);
        Assert.Equal(0, result.ExitCode);
        Assert.StartsWith("git version", result.StandardOutput);
    }

    [Fact]
    public async Task RunAsync_KillsAndReportsTimeout_WhenProcessHangs()
    {
        var watch = Stopwatch.StartNew();

        var result = await ProcessRunner.RunAsync(HangingGit(), TimeSpan.FromSeconds(1), CancellationToken.None);

        Assert.True(result.TimedOut);
        Assert.Equal(-1, result.ExitCode);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"Mất {watch.Elapsed} — timeout không có tác dụng.");
    }

    [Fact]
    public async Task RunAsync_Throws_WhenCallerCancels()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => ProcessRunner.RunAsync(HangingGit(), TimeSpan.FromMinutes(5), cts.Token));
    }

    [Fact]
    public async Task RunAsync_CapsOutput_AndMarksTruncation()
    {
        var psi = new ProcessStartInfo { FileName = "git" };
        psi.ArgumentList.Add("--version");

        var result = await ProcessRunner.RunAsync(psi, TimeSpan.FromSeconds(30), CancellationToken.None, maxOutputChars: 5);

        Assert.Equal("git v" + ProcessRunner.TruncatedMarker, result.StandardOutput);
    }
}
