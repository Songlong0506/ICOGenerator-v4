using System.ComponentModel;
using System.Diagnostics;
using ICOGenerator.Services.Settings;

namespace ICOGenerator.Services.Tools;

public class CommandTools
{
    private readonly IConfiguration _configuration;
    private readonly WorkspaceTools _workspaceTools;
    private readonly int _timeoutSeconds;

    public CommandTools(IConfiguration configuration, WorkspaceTools workspaceTools)
    {
        _configuration = configuration;
        _workspaceTools = workspaceTools;
        // Hard per-command ceiling, configurable (Commands:TimeoutSeconds) so a slow build/install
        // of a larger POC isn't cut off at a fixed 2 minutes.
        _timeoutSeconds = configuration.GetValue("Commands:TimeoutSeconds", 300);
        BuildTimeoutSeconds = configuration.GetValue("Commands:BuildTimeoutSeconds", 600);
    }

    /// <summary>
    /// Trần thời gian cho MỘT lệnh của cổng biên dịch (<c>Commands:BuildTimeoutSeconds</c>).
    /// <para>
    /// Rộng hơn trần của lệnh do agent gọi vì hai bên chờ hai thứ khác nhau: lệnh của agent chiếm chỗ
    /// trong một vòng lặp đang đốt token, còn cổng build chạy sau khi agent đã xong nên chỉ tốn thời
    /// gian tường. Mà đúng lệnh đắt nhất — <c>npm install</c> một skeleton Angular — thường vượt hai
    /// phút, tức trần cũ biến một bản cài bình thường thành "Command timeout." không nói được gì.
    /// </para>
    /// </summary>
    public int BuildTimeoutSeconds { get; }

    [Description("Run a safe shell command inside the current workspace. Pass workingDirectory (a path RELATIVE to the workspace, e.g. \"04_Implementation/src/backend\") to run the command in that sub-folder — required for builds that must run inside a project folder, because shell operators and 'cd' are blocked. Leave it empty to run at the workspace root.")]
    public async Task<string> RunCommand(string command, string workingDirectory = "") =>
        (await RunCommandAsync(command, workingDirectory)).Output;

    // Bản CÓ CẤU TRÚC của RunCommand (xem CommandResult). Tool ở trên chỉ lấy phần text.
    private Task<CommandResult> RunCommandAsync(string command, string workingDirectory)
    {
        if (string.IsNullOrWhiteSpace(_workspaceTools.CurrentWorkspacePath)) throw new InvalidOperationException("Workspace is not initialized.");
        if (!TryResolveWorkingDirectory(workingDirectory, out var runIn, out var dirError)) return Task.FromResult(Blocked(dirError));
        // The allowlist only matches the command PREFIX and runs via a shell, so "git status && …"
        // or "git status; curl…|bash" would pass the check yet chain arbitrary commands. Reject
        // shell control/redirection/substitution operators so the allowlist actually holds.
        if (ContainsShellOperators(command)) return Task.FromResult(Blocked($"Command blocked for security reason (shell operators are not allowed): {command}"));
        if (ContainsInlineCodeEval(command)) return Task.FromResult(Blocked($"Command blocked for security reason (inline code execution is not allowed): {command}"));
        if (!IsAllowed(command)) return Task.FromResult(Blocked($"Command blocked for security reason: {command}"));
        var isWindows = OperatingSystem.IsWindows();
        var psi = new ProcessStartInfo
        {
            FileName = isWindows ? "cmd.exe" : "/bin/bash",
            WorkingDirectory = runIn,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        if (isWindows)
        {
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(command);
        }
        else
        {
            // "-c" (NOT "-lc"): a login shell sources the profile and enables history expansion ("!"),
            // widening what a command can trigger. Pass via ArgumentList so .NET handles quoting safely.
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(command);
        }
        return ExecuteAsync(psi, command, _timeoutSeconds);
    }

    // Run an allowlisted command with arguments passed LITERALLY (no shell), so operators like
    // & | ; $ ` < > inside an argument are inert data (e.g. a commit message can contain them).
    // The allowlist and inline-eval guards still apply to the executable+flags prefix.
    // environment: biến môi trường THÊM cho tiến trình con — đường duy nhất để đưa bí mật (token Git
    // của dự án) tới lệnh mà không lọt vào displayCommand/log gọi tool. Không phải tham số của model:
    // RunArgs không phải tool, chỉ code phía server gọi nó.
    public async Task<string> RunArgs(IReadOnlyList<string> args, string workingDirectory = "",
        IReadOnlyDictionary<string, string>? environment = null) =>
        (await RunArgsAsync(args, workingDirectory, environment: environment)).Output;

    /// <summary>
    /// Bản CÓ CẤU TRÚC của <see cref="RunArgs"/> — dành cho code phải TỰ QUYẾT theo kết quả lệnh
    /// (cổng biên dịch), thay vì đưa một khối text cho model đọc. <paramref name="timeoutSeconds"/>
    /// bỏ trống ⇒ dùng trần của lệnh thường (<c>Commands:TimeoutSeconds</c>).
    /// </summary>
    public Task<CommandResult> RunArgsAsync(IReadOnlyList<string> args, string workingDirectory = "", int? timeoutSeconds = null,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        if (string.IsNullOrWhiteSpace(_workspaceTools.CurrentWorkspacePath)) throw new InvalidOperationException("Workspace is not initialized.");
        if (args == null || args.Count == 0 || string.IsNullOrWhiteSpace(args[0]))
            return Task.FromResult(Blocked("Command blocked for security reason: empty command."));
        if (!TryResolveWorkingDirectory(workingDirectory, out var runIn, out var dirError))
            return Task.FromResult(Blocked(dirError));

        // The allowlist matches the bare executable name, so reject a path-qualified first token
        // ("/tmp/evil/git", "./node") that could point FileName at an attacker-placed binary.
        if (args[0].Contains('/') || args[0].Contains('\\'))
            return Task.FromResult(Blocked($"Command blocked for security reason (executable must be a bare name, not a path): {args[0]}"));

        var commandLine = string.Join(' ', args);
        if (ContainsInlineCodeEval(commandLine)) return Task.FromResult(Blocked($"Command blocked for security reason (inline code execution is not allowed): {commandLine}"));
        if (!IsAllowed(commandLine)) return Task.FromResult(Blocked($"Command blocked for security reason: {commandLine}"));

        var psi = new ProcessStartInfo
        {
            FileName = args[0],
            WorkingDirectory = runIn,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        for (var i = 1; i < args.Count; i++)
            psi.ArgumentList.Add(args[i]);
        if (environment is not null)
            foreach (var (key, value) in environment)
                psi.Environment[key] = value;

        return ExecuteAsync(psi, commandLine, timeoutSeconds ?? _timeoutSeconds);
    }

    // Lệnh không chạy được (bị chặn, sai thư mục): ExitCode -1 để phía gọi phân biệt với một lệnh
    // đã chạy và trả mã lỗi thật.
    private static CommandResult Blocked(string message) => new(-1, message);

    /// <summary>
    /// Thư mục chạy lệnh: rỗng ⇒ GỐC workspace (hành vi mặc định), có giá trị ⇒ thư mục con tương đối
    /// đã qua ĐÚNG chốt chặn path-traversal/symlink của các tool file
    /// (<see cref="WorkspaceTools.GetSafeFullPath"/>) — không viết lại một bản kiểm tra thứ hai.
    /// <para>
    /// Vì sao tham số này phải tồn tại: allowlist chặn mọi toán tử shell và <c>cd</c> không nằm trong
    /// <c>Commands:Allowed</c>, nên nếu không có nó thì MỌI lệnh đều chạy ở gốc workspace — mà gốc
    /// workspace không phải git repo và cũng không phải thư mục dự án để <c>dotnet build</c>/<c>npm</c>
    /// chạy được. Sai thư mục thì trả về LỖI DẠNG CHUỖI (không ném): mọi đường ra của tool là
    /// observation để model đọc rồi gọi lại cho đúng.
    /// </para>
    /// <para>
    /// Public vì <see cref="GitTools"/> giải cùng một đường dẫn để kiểm tra thư mục đó có phải
    /// git repo không — hai nơi giải đường dẫn theo hai cách là cách chắc chắn để một nơi chặt hơn
    /// nơi kia.
    /// </para>
    /// </summary>
    public bool TryResolveWorkingDirectory(string? relativePath, out string fullPath, out string error)
    {
        error = string.Empty;
        fullPath = _workspaceTools.CurrentWorkspacePath;

        if (string.IsNullOrWhiteSpace(relativePath))
            return true;

        // Ngoài một agent run (workspace chưa được set) thì không có gốc nào để giải đường dẫn tương đối:
        // trả lỗi thay vì để Path.GetFullPath ném ArgumentException từ sâu trong tool.
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            error = "Workspace is not initialized.";
            return false;
        }

        try
        {
            fullPath = _workspaceTools.GetSafeFullPath(relativePath.Trim());
        }
        catch (InvalidOperationException)
        {
            error = $"Command blocked for security reason (working directory escapes the workspace): {relativePath}";
            return false;
        }

        if (!Directory.Exists(fullPath))
        {
            error = $"Working directory does not exist in the workspace: {relativePath}";
            return false;
        }

        return true;
    }

    // Hard cap on how much of each stream we keep in memory, so a runaway command (build loop, huge
    // tree listing) can't OOM the worker. We still drain the rest so the child never blocks on a full pipe.
    private const int MaxOutputChars = 100_000;

    private async Task<CommandResult> ExecuteAsync(ProcessStartInfo psi, string displayCommand, int timeoutSeconds)
    {
        // Không có TTY nào để người dùng gõ mật khẩu: git gặp remote HTTPS thiếu credential sẽ NGỒI CHỜ
        // tới khi chạm timeout của lệnh (mặc định 120s) rồi bị kill — một lỗi cấu hình biến thành
        // "Command timeout." không nói được gì. Tắt prompt để git fail NGAY với đúng lý do
        // ("could not read Username"), và người vận hành đọc log là biết phải cấu hình credential.
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";

        using var process = Process.Start(psi);
        if (process == null) return Blocked("Cannot start process.");
        var outputTask = ReadCappedAsync(process.StandardOutput);
        var errorTask = ReadCappedAsync(process.StandardError);
        // Keep one reference to the wait task: WaitForExitAsync() returns a *different* Task each
        // call, so a fresh call would never equal the WhenAny winner and force every command to time out.
        // Task.Delay also observes the run token, so it completes on a cancel/shutdown, not only on timeout.
        var runToken = _workspaceTools.RunCancellationToken;
        var waitTask = process.WaitForExitAsync();
        var completed = await Task.WhenAny(waitTask, Task.Delay(TimeSpan.FromSeconds(timeoutSeconds), runToken));
        if (completed != waitTask)
        {
            try { process.Kill(true); } catch { }
            // Cancellation (workflow cancel / app shutdown) must propagate so the run is treated as
            // interrupted, not as a plain command timeout that the agent could "retry".
            if (runToken.IsCancellationRequested) throw new OperationCanceledException(runToken);
            return Blocked("Command timeout.");
        }
        return new CommandResult(process.ExitCode, $"""
Command: {displayCommand}
ExitCode: {process.ExitCode}

Output:
{await outputTask}

Error:
{await errorTask}
""");
    }

    private static async Task<string> ReadCappedAsync(StreamReader reader)
    {
        var buffer = new char[8192];
        var sb = new System.Text.StringBuilder();
        var truncated = false;
        int read;
        while ((read = await reader.ReadAsync(buffer, 0, buffer.Length)) > 0)
        {
            if (sb.Length >= MaxOutputChars) { truncated = true; continue; } // keep draining, stop storing
            var remaining = MaxOutputChars - sb.Length;
            sb.Append(buffer, 0, Math.Min(read, remaining));
            if (read > remaining) truncated = true;
        }
        if (truncated) sb.Append("\n…[output truncated]");
        return sb.ToString();
    }

    private bool IsAllowed(string command)
    {
        var allowed = ToolAllowlists.ReadCommands(_configuration);
        // Khớp theo ranh giới "từ": lệnh phải bằng đúng entry hoặc entry + khoảng trắng + tham số.
        // StartsWith trần sẽ cho qua cả "npmEVIL" cho entry "npm" (rò rỉ allowlist).
        return allowed.Any(x =>
            command.Equals(x, StringComparison.OrdinalIgnoreCase)
            || command.StartsWith(x + " ", StringComparison.OrdinalIgnoreCase));
    }

    // Shell operators that chain/redirect/substitute commands (& | ; ` $ < > and newlines).
    // No allowed command needs these, so blocking them keeps execution to one allowlisted command.
    private static readonly char[] ShellOperators = { '&', '|', ';', '`', '$', '<', '>', '\n', '\r' };

    private static bool ContainsShellOperators(string command) =>
        command.IndexOfAny(ShellOperators) >= 0;

    // Interpreters like node/dotnet are allowlisted (needed to build/run a POC), but a few flags
    // turn them into arbitrary-code evaluators (`node -e`, `dotnet fsi`) with no shell operator,
    // sailing past every other guard. Block those inline-eval forms while permitting normal usage.
    private static bool ContainsInlineCodeEval(string command)
    {
        var tokens = command.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return false;

        var exe = Path.GetFileNameWithoutExtension(tokens[0]).ToLowerInvariant();

        return exe switch
        {
            "node" or "nodejs" => tokens.Skip(1).Any(t =>
                t is "-e" or "--eval" or "-p" or "--print"
                || t.StartsWith("--eval=", StringComparison.Ordinal)
                || t.StartsWith("--print=", StringComparison.Ordinal)),
            "dotnet" => tokens.Length > 1
                && (tokens[1].Equals("fsi", StringComparison.OrdinalIgnoreCase)
                    || tokens[1].Equals("script", StringComparison.OrdinalIgnoreCase)),
            _ => false
        };
    }
}
