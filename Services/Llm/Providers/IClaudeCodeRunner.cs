using ICOGenerator.Localization;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace ICOGenerator.Services.Llm.Providers;

/// <summary>Một lần chạy <c>claude -p</c>: đối số, system prompt (ghi ra file) và dòng JSON đưa vào stdin.</summary>
/// <param name="Arguments">Đối số của CLI, KHÔNG gồm <c>--system-prompt-file</c> (runner tự thêm kèm đường dẫn file tạm).</param>
public sealed record ClaudeCodeInvocation(IReadOnlyList<string> Arguments, string SystemPrompt, string StdinLine);

/// <summary>Chạy Claude Code CLI và trả từng dòng stdout (mỗi dòng một sự kiện stream-json). Tách ra để test thay được.</summary>
public interface IClaudeCodeRunner
{
    IAsyncEnumerable<string> RunAsync(ClaudeCodeInvocation invocation, CancellationToken cancellationToken);

    /// <summary>Kho phiên giữ sống; null = runner không giữ phiên (mọi lượt chạy một phát).</summary>
    IClaudeCodeSessionPool? Sessions => null;
}
