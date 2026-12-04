namespace ICOGenerator.Configuration;

/// <summary>
/// Section <c>DebugMcp</c>: endpoint MCP CHỈ ĐỌC cho Claude Code (extension VS Code) soi dữ liệu một dự án khi
/// debug — hội thoại BA, tài liệu, file workspace (Product Brief, <c>poc-demo.html</c>…), lời gọi model, task
/// pipeline, log hệ thống. Cơ chế + cách nối Claude Code: <c>docs/operations.md</c> (mục "Debug bằng Claude Code qua MCP").
/// <para>
/// Section này cố ý KHÔNG có trong <c>appsettings.json</c>: token là bí mật, chỉ nạp bằng biến môi trường
/// (<c>DebugMcp__Enabled=true</c>, <c>DebugMcp__Token=...</c>). Tắt mặc định; bật mà token ngắn hơn
/// <see cref="MinTokenLength"/> ⇒ endpoint KHÔNG được map và app log Warning — không bao giờ mở endpoint
/// với token yếu hoặc rỗng.
/// </para>
/// </summary>
public sealed class DebugMcpSettings
{
    public const string SectionName = "DebugMcp";

    /// <summary>Đường dẫn endpoint MCP (Streamable HTTP).</summary>
    public const string EndpointPath = "/mcp/debug";

    public const int MinTokenLength = 32;

    public bool Enabled { get; set; }

    /// <summary>Bearer token mà client phải gửi ở header <c>Authorization: Bearer ...</c>.</summary>
    public string? Token { get; set; }

    /// <summary>Bật thật sự = cờ bật VÀ token đủ dài.</summary>
    public bool IsActive => Enabled && (Token?.Length ?? 0) >= MinTokenLength;
}
