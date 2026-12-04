using ICOGenerator.Configuration;
using ICOGenerator.Data;
using ICOGenerator.Extensions;
using ICOGenerator.Mcp;
using ICOGenerator.Services.Organization;
using ICOGenerator.Services.Security;
using ICOGenerator.Services.Settings;
using Hangfire;
using Serilog;

// Console Windows mặc định dùng code page OEM (437/850) ⇒ ký tự có dấu trong log (tên dự án, nội dung
// người dùng, thông điệp exception) ra thành "?". Ép UTF-8 trước khi sink Console đầu tiên được tạo.
Console.OutputEncoding = System.Text.Encoding.UTF8;

// Bootstrap logger: bắt cả lỗi xảy ra TRƯỚC khi host dựng xong (đọc config, build DI, migrate DB ở
// DbInitializer). Sau khi host build xong, UseSerilog thay nó bằng logger cấu hình đầy đủ từ appsettings.
Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    // Thay logging Console mặc định của ASP.NET bằng Serilog. MinimumLevel/sink/enrich đọc từ section
    // "Serilog" trong appsettings (đổi mức log không cần build lại); ReadFrom.Services nạp enricher/sink
    // đăng ký qua DI; FromLogContext cho phép gắn thuộc tính theo phạm vi (vd ProjectId) vào log.
    builder.Host.UseSerilog((context, services, configuration) => configuration
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext());

    builder.Services.AddIcoGeneratorApplication(builder.Configuration, builder.Environment);

    var app = builder.Build();

    // Bỏ qua SSO chỉ cần MỘT giá trị trong appsettings (IdentityServer:LocalRole) ⇒ nói to mỗi lần khởi
    // động, để một máy triển khai lỡ giữ giá trị dev không lặng lẽ cho mọi người vào mà không xác thực.
    var identityServer = app.Services.GetRequiredService<IdentityServerSettings>();
    if (identityServer.IsLocalLogin)
        app.Logger.LogWarning(
            "LOCAL login is enabled (IdentityServer:LocalRole = {LocalRole}): NO SSO, every visitor is granted this role. Leave this key empty in real deployments",
            identityServer.LocalRole);

    // Allowlist tool đã chuyển vào section (Commands:Allowed, AgentWorkspace:AllowedFileExtensions); key cũ ở
    // gốc vẫn được đọc làm đường lùi, nhưng nhắc để máy triển khai cũ chuyển file — xem ToolAllowlists.
    if (ToolAllowlists.UsesLegacyKeys(app.Configuration))
        app.Logger.LogWarning(
            "appsettings still uses the legacy root keys AllowedCommands/AllowedFileExtensions. Move them to Commands:Allowed and AgentWorkspace:AllowedFileExtensions (saving the Settings page does this)");

    await DbInitializer.InitializeAsync(app.Services);
    // Lịch đồng bộ OrgUnits/Associates từ employee-api (Hangfire) — sau DbInitializer vì cần bảng đã có
    // để biết DB còn trống mà chạy bù ngay.
    await OrganizationSyncJob.ScheduleAsync(app.Services);

    if (!app.Environment.IsDevelopment())
    {
        app.UseExceptionHandler("/Home/Error");
        app.UseHsts();
    }

    // Một dòng log tóm tắt có cấu trúc cho mỗi HTTP request (method, path, status, thời lượng) thay cho
    // log mặc định dài dòng của ASP.NET. Đặt sớm để bao trùm toàn bộ pipeline phía sau.
    app.UseSerilogRequestLogging();

    // Baseline security headers on every response (defense-in-depth against MIME sniffing and clickjacking).
    // No global CSP here so existing inline scripts/styles keep working; the LLM-generated mockup is sandboxed
    // separately on its own endpoint (ProjectsController.Mockup).
    app.Use(async (context, next) =>
    {
        var headers = context.Response.Headers;
        headers["X-Content-Type-Options"] = "nosniff";
        headers["X-Frame-Options"] = "SAMEORIGIN";
        headers["Referrer-Policy"] = "no-referrer";
        await next();
    });

    app.UseHttpsRedirection();
    app.UseStaticFiles();
    app.UseRouting();
    // Endpoint MCP debug (tắt mặc định): chặn bằng bearer token TRƯỚC xác thực cookie/SSO — xem docs/operations.md.
    app.UseDebugMcpToken();
    app.UseAuthentication();
    app.UseAuthorization();
    app.MapControllerRoute(name: "default", pattern: "{controller=Projects}/{action=Index}/{id?}");
    app.MapDebugMcp();
    app.MapHangfireDashboard("/hangfire", new DashboardOptions
    {
        Authorization = [new HangfireDashboardAuthorizationFilter()],
        DashboardTitle = "Ideapp jobs",
    });
    app.Run();
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    // Đưa lỗi khởi động vào log Fatal thay vì để stack trace trần ra stderr. HostAbortedException là
    // bình thường khi chạy công cụ EF design-time (dotnet ef migrations/database) nên không coi là Fatal.
    Log.Fatal(ex, "ICOGenerator terminated unexpectedly during startup");
}
finally
{
    // Flush mọi log còn nằm trong buffer (sink File) trước khi tiến trình thoát.
    Log.CloseAndFlush();
}
