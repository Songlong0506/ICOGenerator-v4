using System.Security.Cryptography;
using System.Text;
using ICOGenerator.Configuration;

namespace ICOGenerator.Mcp;

/// <summary>
/// Chốt của endpoint MCP debug: request tới <see cref="DebugMcpSettings.EndpointPath"/> phải mang
/// <c>Authorization: Bearer {DebugMcp:Token}</c>, sai/thiếu ⇒ 401 trước khi tới bất kỳ tool nào.
/// Endpoint cố ý <c>AllowAnonymous</c> với cookie/SSO của app (client MCP không có phiên đăng nhập), nên
/// token này là lớp xác thực DUY NHẤT — so sánh hằng thời gian trên băm SHA-256 để không lộ độ dài/tiền tố.
/// </summary>
public sealed class DebugMcpTokenMiddleware
{
    private readonly RequestDelegate _next;
    private readonly byte[] _expectedHash;
    private readonly ILogger<DebugMcpTokenMiddleware> _logger;

    public DebugMcpTokenMiddleware(RequestDelegate next, DebugMcpSettings settings, ILogger<DebugMcpTokenMiddleware> logger)
    {
        _next = next;
        _logger = logger;
        _expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(settings.Token ?? string.Empty));
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!IsAuthorized(context.Request.Headers.Authorization.ToString()))
        {
            _logger.LogWarning("Debug MCP request rejected: missing or invalid token (from {RemoteIp})",
                context.Connection.RemoteIpAddress);
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.Headers.WWWAuthenticate = "Bearer";
            return;
        }

        await _next(context);
    }

    internal bool IsAuthorized(string? authorizationHeader)
    {
        const string prefix = "Bearer ";
        if (string.IsNullOrEmpty(authorizationHeader)
            || !authorizationHeader.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;

        var presented = SHA256.HashData(Encoding.UTF8.GetBytes(authorizationHeader[prefix.Length..].Trim()));
        return CryptographicOperations.FixedTimeEquals(presented, _expectedHash);
    }
}
