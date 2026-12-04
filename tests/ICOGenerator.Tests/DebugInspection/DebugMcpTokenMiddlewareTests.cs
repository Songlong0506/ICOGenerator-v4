using ICOGenerator.Configuration;
using ICOGenerator.Mcp;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ICOGenerator.Tests.DebugInspection;

// Token là lớp xác thực DUY NHẤT của endpoint MCP debug (endpoint AllowAnonymous với cookie/SSO).
public class DebugMcpTokenMiddlewareTests
{
    private const string Token = "0123456789abcdef0123456789abcdef-test";

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("Bearer", false)]
    [InlineData("Bearer wrong", false)]
    [InlineData("Basic " + Token, false)]
    [InlineData("Bearer " + Token + "x", false)]
    [InlineData("Bearer " + Token, true)]
    [InlineData("bearer " + Token, true)]
    public void IsAuthorized_RequiresExactBearerToken(string? header, bool expected)
    {
        var middleware = new DebugMcpTokenMiddleware(
            _ => Task.CompletedTask, new DebugMcpSettings { Enabled = true, Token = Token },
            NullLogger<DebugMcpTokenMiddleware>.Instance);

        Assert.Equal(expected, middleware.IsAuthorized(header));
    }

    [Fact]
    public async Task InvokeAsync_WithoutToken_Returns401AndDoesNotCallNext()
    {
        var called = false;
        var middleware = new DebugMcpTokenMiddleware(
            _ => { called = true; return Task.CompletedTask; }, new DebugMcpSettings { Enabled = true, Token = Token },
            NullLogger<DebugMcpTokenMiddleware>.Instance);
        var context = new DefaultHttpContext();

        await middleware.InvokeAsync(context);

        Assert.False(called);
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
    }

    [Theory]
    [InlineData(false, Token, false)]
    [InlineData(true, null, false)]
    [InlineData(true, "too-short", false)]
    [InlineData(true, Token, true)]
    public void IsActive_NeedsFlagAndLongToken(bool enabled, string? token, bool expected) =>
        Assert.Equal(expected, new DebugMcpSettings { Enabled = enabled, Token = token }.IsActive);
}
