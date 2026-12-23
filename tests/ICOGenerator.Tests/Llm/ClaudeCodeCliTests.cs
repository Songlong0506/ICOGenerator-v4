using ICOGenerator.Services.Llm.Providers;
using Xunit;

namespace ICOGenerator.Tests.Llm;

/// <summary>
/// Tìm và khởi động lệnh <c>claude</c> thật. Hai ca từng hỏng trên máy Windows cài CLI bằng npm: app chạy
/// <c>claude.cmd</c> nên cmd.exe làm vỡ <c>--json-schema</c>; và CLI thoát ngay thì người dùng chỉ thấy "The pipe is being
/// closed" thay vì lý do CLI in ra stderr.
/// </summary>
public class ClaudeCodeCliTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("icogen-cli-test-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Touch(params string[] parts)
    {
        var path = Path.Combine([_root, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Empty);
        return path;
    }

    [Fact]
    public void NpmScript_ResolvesToTheNativeBinaryBehindIt()
    {
        var script = Touch("claude.cmd");
        Assert.Equal(script, ClaudeCodeCli.FindBinary(script)); // gói npm đời cũ: không có bản native để thay

        var native = Touch("node_modules", "@anthropic-ai", "claude-code", "bin", "claude.exe");
        Assert.Equal(native, ClaudeCodeCli.FindBinary(script));
        Assert.Equal(native, ClaudeCodeCli.FindBinary(Touch("node_modules", ".bin", "claude.cmd")));
        Assert.Equal(native, ClaudeCodeCli.FindBinary(native));
    }

    [Fact]
    public async Task CliThatExitsAtStartup_ReportsItsOwnMessage_NotTheBrokenPipe()
    {
        var script = Path.Combine(_root, OperatingSystem.IsWindows() ? "fake.cmd" : "fake.sh");
        File.WriteAllText(script, OperatingSystem.IsWindows()
            ? "@echo --json-schema is not valid JSON 1>&2\r\n@exit /b 3\r\n"
            : "#!/bin/sh\necho '--json-schema is not valid JSON' >&2\nexit 3\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        // Lớn hơn bộ đệm của ống, để lệnh ghi chắc chắn còn dở lúc tiến trình thoát.
        var input = new string('x', 4_000_000);
        var invocation = new ClaudeCodeInvocation([], "system", input);
        var none = new Dictionary<string, string>();

        using var oneShot = ClaudeCodeProcess.Start(script, invocation, none);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in oneShot.RunToEndAsync(input, CancellationToken.None)) { }
        });
        Assert.Contains("--json-schema is not valid JSON", error.Message);

        using var session = ClaudeCodeProcess.Start(script, invocation, none);
        error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in session.SendAsync(input, CancellationToken.None)) { }
        });
        Assert.Contains("--json-schema is not valid JSON", error.Message);
    }
}
