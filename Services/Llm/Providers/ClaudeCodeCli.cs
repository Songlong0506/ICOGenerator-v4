using System.Runtime.CompilerServices;

namespace ICOGenerator.Services.Llm.Providers;

/// <summary>
/// Tìm và chạy lệnh <c>claude</c> (Claude Code CLI) đã cài và ĐÃ ĐĂNG NHẬP trên máy đang chạy app. Đây là thứ
/// cho phép dùng model Claude bằng gói Claude Pro/Max của người chạy máy thay vì API key: app không cầm
/// credential nào, mọi lời gọi đi qua chính CLI chính thức.
/// </summary>
public sealed class ClaudeCodeCli : IClaudeCodeRunner, IDisposable
{
    /// <summary>Scheme của ô Endpoint đánh dấu "model này chạy qua Claude Code CLI", vd. <c>claude-code://subscription</c>.</summary>
    public const string EndpointScheme = "claude-code";

    public const string MissingMessage =
        "Không thấy Claude Code CLI (lệnh `claude`) trên máy đang chạy app. Cài Claude Code, chạy `claude` một lần "
        + "để đăng nhập gói Pro/Max, rồi thử lại. Đã cài ở chỗ khác thì ghi đường dẫn vào Llm:ClaudeCode:BinaryPath.";

    private readonly string? _configuredPath;
    private readonly IReadOnlyDictionary<string, string> _environment;
    private readonly ClaudeCodeSessionPool _sessions;

    public ClaudeCodeCli(string? configuredPath = null, IReadOnlyDictionary<string, string>? environment = null)
    {
        _configuredPath = configuredPath;
        _environment = environment ?? new Dictionary<string, string>();
        _sessions = new ClaudeCodeSessionPool(invocation => ClaudeCodeProcess.Start(FindBinary(_configuredPath), invocation, _environment));
    }

    public static bool IsClaudeCodeEndpoint(string? endpoint) =>
        OpenAiCompatibility.UriOf(endpoint) is { } uri
        && uri.Scheme.Equals(EndpointScheme, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Đường dẫn lệnh <c>claude</c>, hoặc null khi không thấy. Thứ tự: cấu hình → PATH → các chỗ trình cài hay
    /// đặt → bản đi kèm extension Claude Code của VS Code (extension không tự thêm vào PATH).
    /// <para>
    /// Trên Windows <c>claude.cmd</c> (cài bằng npm) là lựa chọn CUỐI: đối số đi qua cmd.exe bị hỏng dấu ngoặc kép, nên
    /// <c>--json-schema</c> tới CLI là JSON vỡ và mọi lời gọi structured output hỏng. Gặp nó — kể cả khi cấu hình trỏ
    /// thẳng vào nó — thì chạy <c>claude.exe</c> mà nó bọc (<see cref="NativeBinaryBehind"/>).
    /// </para>
    /// </summary>
    public static string? FindBinary(string? configuredPath)
    {
        var own = Environment.ExpandEnvironmentVariables(configuredPath?.Trim().Trim('"') ?? string.Empty);
        if (own.Length > 0)
            return File.Exists(own) ? NativeBinaryBehind(own) ?? own : null;

        var name = OperatingSystem.IsWindows() ? "claude.exe" : "claude";
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        dirs.AddRange(new[]
        {
            Path.Combine(home, ".local", "bin"),
            Path.Combine(home, ".claude", "local"),
            Path.Combine(home, ".npm-global", "bin"),
            Path.Combine(home, ".bun", "bin"),
            "/usr/local/bin",
            "/opt/homebrew/bin",
        });
        foreach (var variable in new[] { "APPDATA", "LOCALAPPDATA" })
            if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } root)
                dirs.Add(Path.Combine(root, "npm"));

        foreach (var dir in dirs)
            if (SafeExists(Path.Combine(dir, name)))
                return Path.Combine(dir, name);

        var scripts = OperatingSystem.IsWindows()
            ? dirs.Select(dir => Path.Combine(dir, "claude.cmd")).Where(SafeExists).ToList()
            : new List<string>();
        if (scripts.Select(NativeBinaryBehind).FirstOrDefault(path => path != null) is { } native)
            return native;

        var bundled = new List<string>();
        foreach (var editor in new[] { ".vscode", ".vscode-insiders", ".cursor", ".windsurf" })
        {
            var extensions = Path.Combine(home, editor, "extensions");
            if (!Directory.Exists(extensions))
                continue;
            foreach (var extension in Directory.EnumerateDirectories(extensions, "anthropic.claude-code-*"))
                if (SafeExists(Path.Combine(extension, "resources", "native-binary", name)))
                    bundled.Add(Path.Combine(extension, "resources", "native-binary", name));
        }
        return bundled.OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault() ?? scripts.FirstOrDefault();
    }

    /// <summary>
    /// <c>claude.exe</c> thật nằm sau một <c>claude.cmd</c> do npm sinh (cài toàn cục, hoặc <c>node_modules/.bin</c> của
    /// một project); null khi file không phải <c>.cmd</c> hoặc gói npm đời cũ không kèm bản native.
    /// </summary>
    internal static string? NativeBinaryBehind(string path)
    {
        if (!Path.GetExtension(path).Equals(".cmd", StringComparison.OrdinalIgnoreCase)
            || Path.GetDirectoryName(Path.GetFullPath(path)) is not { } dir)
            return null;

        var package = Path.Combine("@anthropic-ai", "claude-code", "bin", "claude.exe");
        return new[] { Path.Combine(dir, "node_modules", package), Path.GetFullPath(Path.Combine(dir, "..", package)) }
            .FirstOrDefault(SafeExists);
    }

    /// <summary>
    /// Đặt đè <paramref name="overrides"/> (<c>Llm:ClaudeCode:Environment</c>) lên môi trường mà tiến trình
    /// <c>claude</c> thừa hưởng từ app. Đây là chỗ cấu hình mạng riêng cho CLI — nó KHÔNG đi qua HttpClient nên
    /// <c>Llm:Proxy</c> không với tới. Ca điển hình: <c>HTTPS_PROXY</c> của máy trỏ thẳng proxy công ty đòi
    /// NTLM/Kerberos (extension VS Code chạy được vì VS Code tự xác thực hộ), khai ở đây relay px/CNTLM local.
    /// Giá trị rỗng ⇒ gỡ hẳn biến. Mọi biến trùng tên KHÁC hoa thường cũng bị gỡ: trên Linux <c>https_proxy</c>
    /// và <c>HTTPS_PROXY</c> là hai biến, để sót bản cũ thì không biết CLI sẽ đọc bản nào.
    /// </summary>
    public static void ApplyEnvironment(IDictionary<string, string?> target, IReadOnlyDictionary<string, string> overrides)
    {
        foreach (var (name, value) in overrides)
        {
            foreach (var existing in target.Keys.Where(k => k.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList())
                target.Remove(existing);
            if (value.Length > 0)
                target[name] = value;
        }
    }

    private static bool SafeExists(string path)
    {
        try { return File.Exists(path); }
        catch (Exception) { return false; }
    }

    public async IAsyncEnumerable<string> RunAsync(
        ClaudeCodeInvocation invocation, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // Một phát: đưa MỘT dòng vào stdin, đóng stdin, đọc tới hết — CLI tự thoát sau lượt đó.
        using var process = ClaudeCodeProcess.Start(FindBinary(_configuredPath), invocation, _environment);
        await foreach (var line in process.RunToEndAsync(invocation.StdinLine, cancellationToken).ConfigureAwait(false))
            yield return line;
    }

    /// <summary>
    /// Các biến môi trường mà một phiên Claude Code ĐANG CHẠY đặt cho tiến trình con của nó. App được khởi
    /// động từ bên trong Claude Code (terminal của phiên, skill verify…) thì tiến trình <c>claude</c> của app
    /// thừa hưởng chúng và tự coi mình là phiên con của phiên đó. Đo thật (CLI 2.1.280, bắt request bằng một
    /// endpoint giả): có <c>CLAUDE_CODE_ENTRYPOINT</c> hoặc <c>CLAUDE_AGENT_SDK_VERSION</c> là MỖI lời gọi
    /// kéo theo một request "đặt tên phiên" chở lại TOÀN BỘ nội dung lượt đó — gấp đôi token đầu vào, không
    /// hiện trong call log vì nó không đi qua stream của lời gọi chính. <c>CLAUDE_EFFORT</c> thì đổi mức suy
    /// luận theo phiên cha. Gỡ trước khi áp <c>Llm:ClaudeCode:Environment</c> — ai cần thì khai lại ở đó.
    /// Cố ý là danh sách đóng chứ không gỡ cả nhóm <c>CLAUDE*</c>: <c>CLAUDE_CONFIG_DIR</c>,
    /// <c>CLAUDE_CODE_GIT_BASH_PATH</c>… là cấu hình thật của máy.
    /// </summary>
    internal static readonly string[] InheritedSessionVariables =
    [
        "CLAUDECODE", "CLAUDE_CODE_ENTRYPOINT", "CLAUDE_AGENT_SDK_VERSION", "CLAUDE_CODE_SESSION_ID",
        "CLAUDE_CODE_CHILD_SESSION", "CLAUDE_PID", "CLAUDE_CODE_MESSAGING_SOCKET", "CLAUDE_CODE_MESSAGING_TOKEN",
        "CLAUDE_CODE_SESSION_ATTENDED", "CLAUDE_CODE_EXECPATH", "CLAUDE_CODE_ENABLE_SDK_FILE_CHECKPOINTING",
        "CLAUDE_CODE_ENABLE_TASKS", "CLAUDE_EFFORT", "CLAUDE_CODE_SSE_PORT",
    ];

    /// <summary>Môi trường của tiến trình <c>claude</c>: bỏ dấu vết phiên cha, rồi áp cấu hình riêng.</summary>
    internal static void PrepareEnvironment(IDictionary<string, string?> target, IReadOnlyDictionary<string, string> overrides)
    {
        foreach (var name in target.Keys
                     .Where(k => InheritedSessionVariables.Contains(k, StringComparer.OrdinalIgnoreCase))
                     .ToList())
            target.Remove(name);
        ApplyEnvironment(target, overrides);
    }

    // ── Phiên giữ sống ─────────────────────────────────────────────────────────────────────────────────

    public IClaudeCodeSessionPool Sessions => _sessions;

    public void Dispose() => _sessions.Dispose();
}
