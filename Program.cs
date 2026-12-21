using ICOGenerator.Configuration;
using ICOGenerator.Extensions;
using ICOGenerator.Mcp;
using ICOGenerator.Services.Organization;
using Hangfire;
using Serilog;
using ICOGenerator.Startup;
using ICOGenerator.Web.Filters;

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
    // Mọi thẻ <script>/<link> của layout và view đều có asp-append-version (?v=<hash nội dung>) ⇒ file đổi là
    // URL đổi, nên các URL đó cache được vĩnh viễn — mỗi lượt chuyển trang không còn ~8 request 304 chỉ để
    // hỏi lại "file có đổi không". URL không có ?v giữ nguyên hành vi cũ.
    // Nén CHỈ áp cho file tĩnh (có phần mở rộng, không phải route MVC): HTML/JSON động giữ nguyên không nén
    // vì trang có antiforgery token (BREACH). Xem AddStaticAssetCompression.
    app.UseWhen(ctx => Path.HasExtension(ctx.Request.Path.Value), branch => branch.UseResponseCompression());
    app.UseStaticFiles(new StaticFileOptions
    {
        OnPrepareResponse = ctx =>
        {
            // Font của thư viện dưới /lib được CSS của chính thư viện gọi kèm hash phiên bản (vd
            // bootstrap-icons.woff2?e3485…) — query đó đổi theo phiên bản nên cũng cache vĩnh viễn được.
            var request = ctx.Context.Request;
            if (request.Query.ContainsKey("v")
                || (request.Path.StartsWithSegments("/lib") && request.QueryString.HasValue))
                ctx.Context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
        }
    });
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
