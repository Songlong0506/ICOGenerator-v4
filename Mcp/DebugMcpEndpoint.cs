using ICOGenerator.Configuration;

namespace ICOGenerator.Mcp;

/// <summary>Map endpoint MCP debug vào pipeline — chỉ khi <see cref="DebugMcpSettings.IsActive"/>.</summary>
public static class DebugMcpEndpoint
{
    /// <summary>Gọi TRƯỚC <c>UseAuthentication</c>: request MCP bị chặn bằng token trước khi đụng cookie/SSO.</summary>
    public static void UseDebugMcpToken(this WebApplication app)
    {
        var settings = app.Services.GetRequiredService<DebugMcpSettings>();
        if (!settings.IsActive)
        {
            if (settings.Enabled)
                app.Logger.LogWarning(
                    "DebugMcp:Enabled is true but DebugMcp:Token is shorter than {MinLength} characters: the debug MCP endpoint is NOT mapped",
                    DebugMcpSettings.MinTokenLength);
            return;
        }

        app.UseWhen(
            ctx => ctx.Request.Path.StartsWithSegments(DebugMcpSettings.EndpointPath),
            branch => branch.UseMiddleware<DebugMcpTokenMiddleware>());
    }

    public static void MapDebugMcp(this WebApplication app)
    {
        var settings = app.Services.GetRequiredService<DebugMcpSettings>();
        if (!settings.IsActive)
            return;

        app.MapMcp(DebugMcpSettings.EndpointPath).AllowAnonymous().DisableAntiforgery();
        app.Logger.LogWarning(
            "Debug MCP endpoint is ENABLED at {Path}: read-only access to every project's data for bearers of DebugMcp:Token",
            DebugMcpSettings.EndpointPath);
    }
}
