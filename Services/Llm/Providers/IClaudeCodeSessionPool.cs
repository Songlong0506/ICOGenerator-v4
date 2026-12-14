using ICOGenerator.Localization;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace ICOGenerator.Services.Llm.Providers;

/// <summary>
/// Một tiến trình <c>claude -p --input-format stream-json</c> GIỮ SỐNG qua nhiều lượt: mỗi lượt là một dòng
/// stdin, CLI trả lời rồi chờ dòng kế. Hội thoại vì thế là các lượt THẬT trong bộ nhớ của CLI, và prompt cache
/// đọc lại được toàn bộ phần trước — xem <see cref="ClaudeCodeChatClient"/>.
/// </summary>
public interface IClaudeCodeSession : IDisposable
{
    /// <summary>Gửi một lượt user, trả từng dòng stdout tới hết sự kiện <c>result</c> của lượt đó.</summary>
    IAsyncEnumerable<string> SendAsync(string stdinLine, CancellationToken cancellationToken);
}

/// <summary>
/// Kho phiên giữ sống, khoá theo dấu vân tay hội thoại mà phiên đang giữ. Phiên được LẤY RA (không còn trong
/// kho) suốt lượt đang chạy, và chỉ được cất lại khi lượt kết thúc bằng lời gọi tool — tức là còn lượt sau.
/// </summary>
public interface IClaudeCodeSessionPool
{
    /// <summary>Lấy ra phiên đang giữ đúng hội thoại có khoá <paramref name="key"/>, hoặc null.</summary>
    IClaudeCodeSession? Take(string key);

    /// <summary>Mở tiến trình mới với đối số và system prompt của <paramref name="invocation"/> (chưa gửi lượt nào).</summary>
    IClaudeCodeSession Open(ClaudeCodeInvocation invocation);

    /// <summary>Cất phiên lại dưới khoá mới (hội thoại sau lượt vừa xong) để lượt kế tiếp tìm thấy.</summary>
    void Keep(string key, IClaudeCodeSession session);
}
