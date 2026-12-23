using ICOGenerator.Localization;
using ICOGenerator.Configuration;
using ICOGenerator.Application.Agents;
using ICOGenerator.Application.Audit;
using ICOGenerator.Application.DebugInspection;
using ICOGenerator.Application.Evals;
using ICOGenerator.Application.Feedback;
using ICOGenerator.Application.Models;
using ICOGenerator.Application.Notifications;
using ICOGenerator.Application.Projects;
using ICOGenerator.Application.Prompts;
using ICOGenerator.Application.Quality;
using ICOGenerator.Application.Requirements;
using ICOGenerator.Application.Roles;
using ICOGenerator.Application.Usage;
using ICOGenerator.Application.Settings;
using ICOGenerator.Application.SystemLogs;
using ICOGenerator.Data;
using ICOGenerator.Mcp;
using ICOGenerator.Services.Agents;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Diagnostics;
using ICOGenerator.Services.Diagnostics.Checks;
using ICOGenerator.Services.Builds;
using ICOGenerator.Services.Budget;
using ICOGenerator.Services.Evals;
using ICOGenerator.Services.Feedback;
using ICOGenerator.Services.Identity;
using ICOGenerator.Services.Llm;
using ICOGenerator.Services.Logging;
using ICOGenerator.Services.Notifications;
using ICOGenerator.Services.Organization;
using ICOGenerator.Services.Notifications.Channels;
using ICOGenerator.Services.Prompts;
using ICOGenerator.Services.Tools.Registry;
using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Settings;
using ICOGenerator.Services.Requirements.Templates;
using ICOGenerator.Services.Security;
using ICOGenerator.Services.Tools;
using ICOGenerator.Services.Tools.Abstractions;
using ICOGenerator.Services.Tools.Execution;
using ICOGenerator.Services.Tools.PullRequests;
using ICOGenerator.Services.Workflows;
using Hangfire;
using Hangfire.SqlServer;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using System.Security.Claims;
using ICOGenerator.Application.Poc;
using ICOGenerator.Services.Poc;
using ICOGenerator.Services.Common;
using ICOGenerator.Services.Learning;
using ICOGenerator.Services.Repositories;
using ICOGenerator.Application.AgentDashboard;
using ICOGenerator.Application.Documents;
using ICOGenerator.Application.Workflows;
using ICOGenerator.Services.Requirements.Chat;
using ICOGenerator.Services.Requirements.Coverage;
using ICOGenerator.Services.Requirements.Documents;
using ICOGenerator.Services.Requirements.Interview;
using ICOGenerator.Services.Requirements.Maps;
using ICOGenerator.Services.Requirements.Sources;
using ICOGenerator.Services.Requirements.Ux;
using ICOGenerator.Services.Llm.CallLogs;
using ICOGenerator.Services.Llm.Probes;
using ICOGenerator.Services.Llm.Providers;
using ICOGenerator.Application.UserRoles;
using ICOGenerator.Services.Workflows.TaskHandlers;
using ICOGenerator.Domain.Enums;

namespace ICOGenerator.Extensions;

public static class ApplicationServiceCollectionExtensions
{
    public static IServiceCollection AddIcoGeneratorApplication(this IServiceCollection services, IConfiguration configuration, IWebHostEnvironment environment)
    {
        // Validate the antiforgery token on every unsafe verb by default, so a new POST action is
        // CSRF-protected even if it forgets [ValidateAntiForgeryToken]. [IgnoreAntiforgeryToken] opts out.
        services.AddControllersWithViews(options =>
            options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute()));
        services.AddAuthServices(configuration, environment);
        services.AddObservabilityServices(configuration, environment);
        services.AddDatabaseLogServices(configuration);
        // MUST stay Singleton: OnModelCreating captures this instance in the ApiKey value-converter
        // and EF caches that model globally; Scoped/Transient would bind it to a disposed instance.
        services.AddSingleton<IApiKeyProtector, AesApiKeyProtector>();
        // Provider DB suy ra từ "ConnectionStrings:DefaultConnection": có giá trị ⇒ SQL Server (môi trường
        // thật); trống/không có ⇒ Sqlite file ICOGenerator.db — để chạy app end-to-end ở nơi KHÔNG có SQL
        // Server (Claude Code web / CI / máy dev) bằng cách đặt env var ConnectionStrings__DefaultConnection
        // rỗng. Model đã provider-agnostic (test cũng chạy trên Sqlite). Sqlite tạo schema bằng
        // EnsureCreated thay vì Migrate vì migration sinh ra là SQL-Server-specific (xem DbInitializer).
        var connectionString = configuration.GetConnectionString("DefaultConnection");
        services.AddDbContext<AppDbContext>(options =>
        {
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                options.UseSqlite("Data Source=ICOGenerator.db");
            }
            else
            {
                // Retry on transient SQL faults (connection blips, deadlocks) so a momentary glitch while
                // saving a task's status doesn't surface as an unhandled exception and strand the task.
                options.UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure());
            }
        });

        services.AddProjectUseCases();
        services.AddRoleUseCases();
        services.AddRequirementUseCases();
        services.AddAgentUseCases();
        services.AddModelUseCases();
        services.AddUsageUseCases();
        services.AddQualityUseCases();
        services.AddEvalUseCases();
        services.AddPromptStudioUseCases();
        services.AddSettingsUseCases();
        services.AddUserRoleServices();
        services.AddFeedbackUseCases();
        services.AddAuditUseCases();
        services.AddSystemLogUseCases();
        services.AddDebugMcpServices(configuration);
        services.AddNotificationServices(configuration);
        services.AddPromptServices();
        services.AddBudgetServices();
        services.AddLlmServices(configuration);
        services.AddArtifactServices();
        services.AddToolServices();
        services.AddRequirementServices();
        services.AddAgentRuntime();
        services.AddWorkflowServices(configuration);
        services.AddTemplateServices();
        services.AddOrganizationSyncServices(configuration, connectionString);
        services.AddStaticAssetCompression();

        return services;
    }

    // Nén file tĩnh (css/js/svg/json…) bằng Brotli/Gzip. Program.cs chỉ bật middleware cho request tới file
    // tĩnh — HTML/JSON động KHÔNG nén để không mở đường tấn công kiểu BREACH lên trang có antiforgery token.
    // Mức Optimal: ~3–6 ms mỗi file lớn (requirements.js 199 KB → ~57 KB); Fastest của Brotli chỉ còn ~82 KB. File
    // có ?v được trình duyệt cache vĩnh viễn nên nén chỉ chạy ở lượt tải đầu / sau deploy.
    private static IServiceCollection AddStaticAssetCompression(this IServiceCollection services)
    {
        services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
            options.Providers.Add<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProvider>();
            options.Providers.Add<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProvider>();
            options.MimeTypes = Microsoft.AspNetCore.ResponseCompression.ResponseCompressionDefaults.MimeTypes
                .Concat(["image/svg+xml"]);
        });
        services.Configure<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProviderOptions>(
            o => o.Level = System.IO.Compression.CompressionLevel.Optimal);
        services.Configure<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProviderOptions>(
            o => o.Level = System.IO.Compression.CompressionLevel.Optimal);
        return services;
    }

    private static IServiceCollection AddAuthServices(this IServiceCollection services, IConfiguration configuration, IWebHostEnvironment environment)
    {
        // Phân quyền: cache (singleton) chia sẻ giữa các request; PermissionService scoped vì phụ thuộc DbContext.
        services.AddMemoryCache();
        services.AddScoped<IPermissionService, PermissionService>();
        // Phân quyền THEO PROJECT (chặn truy cập chéo bằng GUID đoán/lộ): scoped vì phụ thuộc DbContext.
        services.AddScoped<IProjectAccessGuard, ProjectAccessGuard>();
        // Tra Username → DisplayName cho các bảng "Người tạo/Người sửa": scoped vì phụ thuộc DbContext.
        services.AddScoped<ICOGenerator.Services.Identity.UserDisplayNameResolver>();

        // Audit log thay đổi cấu hình: cần actor từ request hiện tại ⇒ đăng ký IHttpContextAccessor; logger
        // scoped vì dùng DbContext. Đặt ở AddAuthServices cùng PermissionService (cross-cutting bảo mật).
        services.AddHttpContextAccessor();
        services.AddScoped<IAuditLogger, AuditLogger>();

        // Kiểu đăng nhập do IdentityServer:LocalRole quyết định: trống ⇒ SSO Bosch; có giá trị ⇒ tự đăng
        // nhập cục bộ (dev/nội bộ). Singleton để AccountController/_Layout đọc mà không cần IOptions; đăng ký
        // ở CẢ HAI chế độ vì đó là nơi duy nhất trả lời "đang ở chế độ nào".
        var identityServer = configuration.GetSection(IdentityServerSettings.SectionName).Get<IdentityServerSettings>()
            ?? new IdentityServerSettings();
        identityServer.EnsureValid();
        services.AddSingleton(identityServer);

        // Bridge danh tính → AppUser (tra/tự tạo user, đọc DbContext) ⇒ scoped. Dùng ở cả hai chế độ: SSO
        // (user theo claim username) và cục bộ (user mang nhãn ngắn của LocalRole, tạo ở lần đăng nhập đầu).
        services.AddScoped<SsoUserProvisioner>();

        if (identityServer.IsLocalLogin)
            services.AddLocalCookieAuthentication(environment);
        else
            services.AddIdentityServerAuthentication(identityServer, environment);

        // Secure by default: every endpoint requires auth unless it opts out with [AllowAnonymous],
        // so the command-running Settings page stays guarded even if a controller forgets [Authorize].
        services.AddAuthorization(options =>
        {
            options.FallbackPolicy = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .Build();
        });

        return services;
    }

    // Cấu hình cookie phiên đăng nhập của app — dùng chung cho cả hai chế độ: cục bộ coi cookie là nơi
    // đăng nhập trực tiếp; IdentityServer coi cookie là SignInScheme lưu phiên SAU khi OIDC xác thực xong.
    private static void ConfigureAppCookie(CookieAuthenticationOptions options, IWebHostEnvironment environment)
    {
        options.LoginPath = "/Account/Login";
        options.LogoutPath = "/Account/Logout";
        options.AccessDeniedPath = "/Account/AccessDenied";
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        // Always send the auth cookie over HTTPS only; relax to SameAsRequest in Development so
        // the cookie still works over the plain-HTTP local profile (http://localhost:55357).
        options.Cookie.SecurePolicy = environment.IsDevelopment()
            ? CookieSecurePolicy.SameAsRequest
            : CookieSecurePolicy.Always;
    }

    // Đăng nhập cục bộ (IdentityServer:LocalRole có giá trị): chỉ cookie. Không có form mật khẩu —
    // AccountController tự đăng nhập bằng user mang nhãn ngắn của LocalRole khi cookie LoginPath redirect tới.
    private static void AddLocalCookieAuthentication(this IServiceCollection services, IWebHostEnvironment environment)
    {
        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options => ConfigureAppCookie(options, environment));
    }

    // SSO qua IdentityServer: cookie giữ phiên (SignInScheme), OIDC là scheme thách thức (đẩy user sang IdP).
    // Cấu hình OIDC theo mẫu Bosch (implicit "token id_token", lấy claim từ userinfo). Điểm mấu chốt là
    // OnTokenValidated: bắc cầu danh tính SSO về một AppUser rồi phát lại claim Name (username gắn quyền
    // sở hữu) + Role (lái toàn bộ phân quyền) — nếu không app sẽ không biết vai trò của người đăng nhập.
    private static void AddIdentityServerAuthentication(this IServiceCollection services, IdentityServerSettings ids, IWebHostEnvironment environment)
    {
        services.AddAuthentication(options =>
            {
                options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme;
            })
            .AddCookie(CookieAuthenticationDefaults.AuthenticationScheme, options => ConfigureAppCookie(options, environment))
            .AddOpenIdConnect(OpenIdConnectDefaults.AuthenticationScheme, o =>
            {
                o.SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;
                o.Authority = ids.BaseURL;
                o.ClientId = ids.Client_Id;
                if (!string.IsNullOrWhiteSpace(ids.ClientSecret))
                    o.ClientSecret = ids.ClientSecret;
                o.ResponseType = string.IsNullOrWhiteSpace(ids.ResponseType) ? "token id_token" : ids.ResponseType;
                o.SaveTokens = true;
                o.Scope.Clear();
                o.Scope.Add("openid");
                o.Scope.Add("profile");
                o.Scope.Add("email");
                if (!string.IsNullOrWhiteSpace(ids.APIName))
                    o.Scope.Add(ids.APIName);
                o.Scope.Add("IdentityServerApi");
                o.GetClaimsFromUserInfoEndpoint = true;
                o.RequireHttpsMetadata = ids.RequireHttpsMetadata;
                // Giữ tên claim gốc (preferred_username/email/name/sub/role) thay vì map sang URI dài, để
                // phần bridge đọc claim ổn định; Name/Role của app do ta tự phát lại theo AppUser bên dưới.
                o.MapInboundClaims = false;
                o.TokenValidationParameters.NameClaimType = ClaimTypes.Name;
                o.TokenValidationParameters.RoleClaimType = ClaimTypes.Role;
                o.Events = new OpenIdConnectEvents
                {
                    OnTokenValidated = ctx => BridgeSsoIdentityAsync(ctx, ids),
                    OnRemoteFailure = HandleSsoFailure
                };
            });
    }

    // Bắc cầu danh tính IdentityServer về AppUser rồi phát lại claim Name (username) + Role của app. Chạy
    // trong OnTokenValidated nên claim id_token (preferred_username/email/name/sub) đã sẵn sàng; claim từ
    // userinfo tới sau vẫn được ghép vào cookie nhưng không cần cho bước tra AppUser (mặc định theo NTID).
    private static async Task BridgeSsoIdentityAsync(TokenValidatedContext context, IdentityServerSettings ids)
    {
        if (context.Principal?.Identity is not ClaimsIdentity identity)
        {
            context.Fail(Loc.T("ApplicationServiceCollectionExtensions.BridgeSsoIdentityAsync"));
            return;
        }

        var username = context.Principal.FindFirstValue("username");
        var displayName = context.Principal.FindFirstValue("name");
        var email = context.Principal.FindFirstValue("email");
        var orgUnitName = context.Principal.FindFirstValue("department");

        // Vai trò do IdentityServer phát (claim "role", có thể nhiều) → tập tên role IS4 đã chuẩn hoá; giữ tất
        // cả vì quyền của chúng giao nhau. Đây là NGUỒN DUY NHẤT của vai trò cho phiên này: không có bản sao nào
        // trong DB để đối chiếu hay để rơi về. Không ánh xạ qua enum ⇒ role mới bên IS4 dùng được ngay.
        var ssoRoles = context.Principal.FindAll("role").Select(c => c.Value).ToList();
        var rolesFromClaims = ids.MapRoles(ssoRoles);

        var provisioner = context.HttpContext.RequestServices.GetRequiredService<SsoUserProvisioner>();
        var appUser = await provisioner.ResolveOrProvisionAsync(
            username, displayName, email, orgUnitName, context.HttpContext.RequestAborted);

        // Provisioner trả null = từ chối truy cập (user bị khóa / username rỗng). Fail rõ ràng để rơi vào
        // OnRemoteFailure → trang AccessDenied, thay vì NRE khi phát lại claim bên dưới.
        if (appUser is null)
        {
            context.Fail(Loc.T("ApplicationServiceCollectionExtensions.BridgeSsoIdentityAsync.2"));
            return;
        }

        // Phát lại claim của app: Name (quyền sở hữu) lấy từ AppUser, Role (phân quyền) lấy từ role claim của
        // IdP. Dọn trước mọi claim CÙNG KIỂU do IdP phát để PermissionService/ProjectAccessGuard chỉ đọc đúng
        // các claim ta vừa dựng. (Chuỗi role thô của IdP nằm ở claim kiểu "role" — MapInboundClaims=false giữ
        // nguyên tên — nên nó không bị dọn ở đây và cũng không được đọc như vai trò của app.)
        foreach (var claim in identity.FindAll(ClaimTypes.Name).ToList())
            identity.RemoveClaim(claim);
        foreach (var claim in identity.FindAll(ClaimTypes.Role).ToList())
            identity.RemoveClaim(claim);
        foreach (var claim in identity.FindAll("display_name").ToList())
            identity.RemoveClaim(claim);
        identity.AddClaim(new Claim(ClaimTypes.Name, appUser.Username));

        // Một claim Role cho MỖI role IS4 — quyền hiệu lực là hợp quyền của cả tập (role chưa cấu hình trong
        // ma trận thì không có quyền gì). Không có role nào là chuyện đáng ngờ (chưa được gán role cho API này,
        // hoặc scope không trả claim role): ghi cảnh báo để người vận hành biết vì sao user đụng AccessDenied.
        if (rolesFromClaims.Count == 0)
        {
            context.HttpContext.RequestServices
                .GetRequiredService<ILoggerFactory>()
                .CreateLogger("ICOGenerator.Sso")
                .LogWarning("SSO user {Username} has no role claim — the session gets no permission.", appUser.Username);
        }
        foreach (var role in rolesFromClaims)
            identity.AddClaim(new Claim(ClaimTypes.Role, role));
        // Tên hiển thị cho UI (left menu…); tách khỏi claim Name vì Name là NTID lái quyền sở hữu.
        identity.AddClaim(new Claim("display_name",
            string.IsNullOrWhiteSpace(appUser.DisplayName) ? appUser.Username : appUser.DisplayName));
    }

    // Đăng nhập SSO thất bại (token bị từ chối ở OnTokenValidated, user hủy ở IdP, lỗi giao thức…): ghi log
    // rồi đưa về trang "không đủ quyền" ([AllowAnonymous]) thay vì ném stack trace. HandleResponse chặn
    // handler chạy tiếp — tránh vòng lặp challenge lại IdP.
    private static Task HandleSsoFailure(RemoteFailureContext context)
    {
        var logger = context.HttpContext.RequestServices
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger("ICOGenerator.Sso");
        logger.LogWarning(context.Failure, "IdentityServer SSO sign-in failed.");
        // Ghép PathBase: Response.Redirect KHÔNG tự thêm, mà trên server app nằm dưới virtual directory IIS.
        context.Response.Redirect(context.Request.PathBase + "/Account/AccessDenied");
        context.HandleResponse();
        return Task.CompletedTask;
    }

    // OpenTelemetry trace + metric — OPT-IN (Otel:Enabled, mặc định TẮT, cùng tinh thần opt-in như
    // Llm:Proxy / StructuredOutput / Budget). Chưa có OTLP collector thì KHÔNG đăng ký gì: tránh sinh
    // lỗi exporter vô nghĩa và không thêm overhead. Khi bật: instrument ASP.NET Core + HttpClient (nên
    // các lời gọi LLM ra ngoài tự thành span — dựng lại được chuỗi agent → model → tool) và metric
    // runtime/HTTP, rồi xuất qua OTLP tới collector (Otel Collector / Jaeger / Tempo / Grafana).
    private static IServiceCollection AddObservabilityServices(this IServiceCollection services, IConfiguration configuration, IWebHostEnvironment environment)
    {
        if (!configuration.GetValue("Otel:Enabled", false))
            return services;

        var serviceName = configuration.GetValue("Otel:ServiceName", "ICOGenerator")!;
        var otlpEndpoint = configuration.GetValue<string>("Otel:OtlpEndpoint");

        // Endpoint trống ⇒ exporter dùng mặc định OTLP gRPC http://localhost:4317.
        void ConfigureOtlp(OtlpExporterOptions options)
        {
            if (!string.IsNullOrWhiteSpace(otlpEndpoint))
                options.Endpoint = new Uri(otlpEndpoint);
        }

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource
                .AddService(serviceName: serviceName, serviceInstanceId: Environment.MachineName)
                .AddAttributes(new KeyValuePair<string, object>[]
                {
                    new("deployment.environment", environment.EnvironmentName)
                }))
            .WithTracing(tracing => tracing
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddOtlpExporter(ConfigureOtlp))
            .WithMetrics(metrics => metrics
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
                .AddOtlpExporter(ConfigureOtlp));

        return services;
    }

    // Chép log Warning+ vào bảng SystemLogs (DatabaseLog:Enabled, mặc định BẬT). Sink đăng ký dưới dạng
    // ILogEventSink nên Program.cs nhặt qua ReadFrom.Services — không cần khai trong Serilog:WriteTo. Sink
    // và writer phải là CÙNG một instance hàng đợi ⇒ Singleton, ILogEventSink trỏ về instance đó. Tắt thì
    // không đăng ký gì: zero overhead, màn System Logs chỉ hiện các dòng đã ghi trước đó.
    private static IServiceCollection AddDatabaseLogServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<DatabaseLogSettings>(configuration.GetSection(DatabaseLogSettings.SectionName));
        if (!configuration.GetValue($"{DatabaseLogSettings.SectionName}:Enabled", true))
            return services;

        services.AddSingleton<DatabaseLogSink>();
        services.AddSingleton<Serilog.Core.ILogEventSink>(sp => sp.GetRequiredService<DatabaseLogSink>());
        services.AddHostedService<DatabaseLogWriter>();
        return services;
    }

    private static IServiceCollection AddProjectUseCases(this IServiceCollection services)
    {
        services.AddScoped<GetProjectListQuery>();
        services.AddScoped<ProjectStatusResolver>();
        services.AddScoped<CreateProjectUseCase>();
        services.AddScoped<UpdateProjectUseCase>();
        services.AddScoped<CloneProjectUseCase>();
        services.AddScoped<UpdateDeliveryConfigUseCase>();
        services.AddScoped<GetMockupFileQuery>();
        services.AddScoped<GetImplementationSourceQuery>();
        services.AddScoped<GetPocReviewQuery>();
        services.AddScoped<GetPocHandoffQuery>();
        services.AddScoped<ListPocCommentsQuery>();
        services.AddScoped<AddPocCommentUseCase>();
        services.AddScoped<WithdrawPocCommentUseCase>();
        services.AddScoped<ReopenPocCommentUseCase>();
        services.AddScoped<CreatePocShareLinkUseCase>();
        services.AddScoped<RevokePocShareLinkUseCase>();
        services.AddScoped<ListPocShareLinksQuery>();
        services.AddScoped<ResolvePocShareTokenQuery>();
        services.AddScoped<ListGuestPocCommentsQuery>();
        services.AddScoped<DeleteGuestPocCommentUseCase>();
        services.AddScoped<SubmitGuestPocCommentsUseCase>();
        services.AddScoped<SearchAssociatesQuery>();
        services.AddScoped<AcceptPocUseCase>();
        services.AddScoped<WithdrawPocAcceptanceUseCase>();
        services.AddScoped<PocAcceptanceGate>();
        // Thử model khác cho Developer ở bước POC (biến thể chạy nền bởi PocVariantWorker, xem AddWorkflowServices).
        services.AddScoped<StartPocVariantUseCase>();
        services.AddScoped<ListPocVariantsQuery>();
        services.AddScoped<DeletePocVariantUseCase>();
        services.AddScoped<GetPocVariantFileQuery>();
        return services;
    }

    private static IServiceCollection AddRoleUseCases(this IServiceCollection services)
    {
        services.AddScoped<GetRolePermissionMatrixQuery>();
        services.AddScoped<SyncRolePermissionsWithIdentityServerUseCase>();
        services.AddScoped<UpdateRolePermissionsUseCase>();
        // Màn User Roles: đọc role / user và gán / thu hồi role trên IdentityServer.
        services.AddScoped<IsIdentityServerSessionExpiredQuery>();
        services.AddScoped<GetIdentityServerRolesQuery>();
        services.AddScoped<SearchLdapUsersQuery>();
        services.AddScoped<GetUsersByRoleQuery>();
        services.AddScoped<AssignUserRoleUseCase>();
        services.AddScoped<WithdrawUserRoleUseCase>();
        return services;
    }

    private static IServiceCollection AddRequirementUseCases(this IServiceCollection services)
    {
        services.AddScoped<GetRequirementWorkspaceQuery>();
        services.AddScoped<GetDocumentDownloadQuery>();
        services.AddScoped<GenerateRequirementDraftUseCase>();
        services.AddScoped<ChatWithBAUseCase>();
        services.AddScoped<RequirementChatWriteGate>();
        services.AddScoped<RetryBAChatTurnUseCase>();
        services.AddScoped<EditLastBAChatMessageUseCase>();
        services.AddScoped<RegenerateBAChatReplyUseCase>();
        services.AddScoped<GetBAChatReplyStateQuery>();
        services.AddScoped<AcknowledgeSourcesUseCase>();
        services.AddScoped<ApproveRequirementUseCase>();
        services.AddScoped<ApproveStageUseCase>();
        services.AddScoped<RejectStageUseCase>();
        services.AddScoped<RequestStageRevisionUseCase>();
        services.AddScoped<RetryWorkflowUseCase>();
        services.AddScoped<StartNewChatUseCase>();
        services.AddScoped<UploadProjectSourceUseCase>();
        services.AddScoped<DeleteProjectSourceUseCase>();
        services.AddScoped<GetSourceFileContentQuery>();
        services.AddScoped<GetDocumentRevisionsQuery>();
        services.AddScoped<GetDocumentRevisionDiffQuery>();
        services.AddScoped<GetBriefVisualQuery>();
        services.AddScoped<ReviseBriefFromNotesUseCase>();
        services.AddScoped<RoutePocFeedbackToRequirementUseCase>();
        services.AddScoped<RoutePocFeedbackToDesignUseCase>();
        services.AddScoped<TriagePocFeedbackUseCase>();
        services.AddScoped<DispatchPocFeedbackUseCase>();
        services.AddScoped<GetLearnedChecklistQuery>();
        services.AddScoped<SaveLearnedChecklistUseCase>();
        services.AddScoped<DisableLearnedChecklistBucketUseCase>();
        services.AddScoped<BlockLearnedChecklistItemUseCase>();
        services.AddScoped<DeleteLearnedChecklistItemUseCase>();
        services.AddScoped<ConfirmSourceColumnMapUseCase>();
        services.AddScoped<ConfirmPermissionMatrixUseCase>();
        services.AddScoped<GetPermissionMatrixQuery>();
        services.AddScoped<ConfirmDataModelUseCase>();
        services.AddScoped<ChangeScreenPatternUseCase>();
        services.AddScoped<GetDataModelQuery>();
        return services;
    }

    private static IServiceCollection AddAgentUseCases(this IServiceCollection services)
    {
        services.AddScoped<GetAgentDashboardQuery>();
        services.AddScoped<GetAgentStatsQuery>();
        services.AddScoped<GetWorkflowStatusQuery>();
        services.AddScoped<StreamWorkflowProgressQuery>();
        services.AddScoped<GetActiveAgentsQuery>();
        services.AddScoped<GetAgentActivityQuery>();
        services.AddScoped<GetAgentCallLogsQuery>();
        services.AddScoped<GetCallLogDetailQuery>();
        services.AddScoped<GetCallLogImageQuery>();
        services.AddScoped<ExportCallLogQuery>();
        services.AddScoped<ExportCallLogTurnQuery>();
        services.AddScoped<GetDocumentPreviewQuery>();
        services.AddScoped<GetAgentManagementPageQuery>();
        services.AddScoped<UpdateAgentUseCase>();
        return services;
    }

    private static IServiceCollection AddModelUseCases(this IServiceCollection services)
    {
        services.AddScoped<ListAiModelsQuery>();
        services.AddScoped<CreateAiModelUseCase>();
        services.AddScoped<UpdateAiModelUseCase>();
        services.AddScoped<DeleteAiModelUseCase>();
        services.AddScoped<TestAiModelConnectionUseCase>();
        services.AddScoped<TestAiModelPromptCacheUseCase>();
        services.AddScoped<GetModelSlotsQuery>();
        services.AddScoped<UpdateModelSlotUseCase>();
        return services;
    }

    private static IServiceCollection AddUsageUseCases(this IServiceCollection services)
    {
        services.AddScoped<GetUsageOverviewQuery>();
        return services;
    }

    private static IServiceCollection AddQualityUseCases(this IServiceCollection services)
    {
        services.AddScoped<GetDeliveryQualityQuery>();
        return services;
    }

    private static IServiceCollection AddEvalUseCases(this IServiceCollection services)
    {
        // Trang Prompt Evals: use case/query scoped (DbContext); runner scoped (DbContext) và worker nền
        // poll run Queued (cùng mẫu AgentTaskWorker). PromptFileCatalog nằm ở AddPromptServices.
        services.AddScoped<GetEvalPageQuery>();
        services.AddScoped<CreateEvalScenarioUseCase>();
        services.AddScoped<UpdateEvalScenarioUseCase>();
        services.AddScoped<DeleteEvalScenarioUseCase>();
        services.AddScoped<StartEvalRunUseCase>();
        services.AddScoped<CancelEvalRunUseCase>();
        services.AddScoped<DeleteEvalRunUseCase>();
        services.AddScoped<GetEvalRunStatusQuery>();
        services.AddScoped<GetEvalRunDetailQuery>();
        services.AddScoped<CompareEvalRunsQuery>();
        services.AddScoped<EvalRunnerService>();
        services.AddScoped<StartJudgeAuditUseCase>();
        services.AddScoped<CancelJudgeAuditUseCase>();
        services.AddScoped<GetJudgeAuditPageQuery>();
        services.AddScoped<GetJudgeAuditDetailQuery>();
        services.AddScoped<JudgeAuditRunnerService>();
        services.AddHostedService<EvalRunWorker>();
        return services;
    }

    private static IServiceCollection AddPromptStudioUseCases(this IServiceCollection services)
    {
        // Prompt Studio (Application/Prompts): tất cả scoped vì dùng DbContext. Danh sách prompt nay nằm
        // trong trang Agents (GetAgentManagementPageQuery); controller này chỉ lo chi tiết/lịch sử.
        services.AddScoped<GetPromptDetailQuery>();
        services.AddScoped<GetPocGalleryQuery>();
        services.AddScoped<GetPromptVersionDiffQuery>();
        services.AddScoped<GetPromptVersionDownloadQuery>();
        services.AddScoped<SavePromptVersionUseCase>();
        services.AddScoped<ActivatePromptVersionUseCase>();
        services.AddScoped<RevertPromptToFileUseCase>();
        return services;
    }

    private static IServiceCollection AddSettingsUseCases(this IServiceCollection services)
    {
        services.AddSingleton<AppSettingsFileStore>();
        services.AddScoped<GetAppSettingsQuery>();
        services.AddScoped<UpdateAppSettingsUseCase>();

        // Nút "Test Environment": runner + từng nhóm kiểm tra. Thêm nhóm = thêm một dòng IEnvironmentCheck ở
        // đây; thứ tự đăng ký là thứ tự hiển thị. Scoped vì vài nhóm đọc AppDbContext (runner tạo scope riêng
        // cho mỗi nhóm để chạy song song).
        services.AddScoped<CheckEnvironmentQuery>();
        services.AddSingleton<EnvironmentDiagnostics>();
        services.AddScoped<IEnvironmentCheck, HostEnvironmentCheck>();
        services.AddScoped<IEnvironmentCheck, DatabaseCheck>();
        services.AddScoped<IEnvironmentCheck, SecretsCheck>();
        services.AddScoped<IEnvironmentCheck, FileSystemCheck>();
        services.AddScoped<IEnvironmentCheck, AuthenticationCheck>();
        services.AddScoped<IEnvironmentCheck, LlmModelsCheck>();
        services.AddScoped<IEnvironmentCheck, PocBrowserCheck>();
        services.AddScoped<IEnvironmentCheck, ToolchainCheck>();
        services.AddScoped<IEnvironmentCheck, EmployeeApiCheck>();
        return services;
    }

    private static IServiceCollection AddAuditUseCases(this IServiceCollection services)
    {
        services.AddScoped<GetAuditLogPageQuery>();
        return services;
    }

    private static IServiceCollection AddSystemLogUseCases(this IServiceCollection services)
    {
        services.AddScoped<GetSystemLogPageQuery>();
        return services;
    }

    // Endpoint MCP chỉ đọc cho Claude Code debug dự án (docs/operations.md). Query + settings đăng ký luôn
    // (rẻ, và test resolve được); server MCP chỉ được dựng khi bật thật — tắt thì không có route nào.
    private static IServiceCollection AddDebugMcpServices(this IServiceCollection services, IConfiguration configuration)
    {
        var settings = configuration.GetSection(DebugMcpSettings.SectionName).Get<DebugMcpSettings>() ?? new DebugMcpSettings();
        services.AddSingleton(settings);

        services.AddScoped<DebugWorkspaceAccess>();
        services.AddScoped<ListDebugProjectsQuery>();
        services.AddScoped<GetDebugProjectOverviewQuery>();
        services.AddScoped<GetDebugProjectStateQuery>();
        services.AddScoped<GetDebugConversationQuery>();
        services.AddScoped<GetDebugDocumentQuery>();
        services.AddScoped<ListDebugWorkspaceFilesQuery>();
        services.AddScoped<ReadDebugWorkspaceFileQuery>();
        services.AddScoped<ListDebugModelCallsQuery>();
        services.AddScoped<GetDebugModelCallQuery>();
        services.AddScoped<ListDebugAgentTasksQuery>();
        services.AddScoped<GetDebugAgentTaskQuery>();
        services.AddScoped<ListDebugPocCommentsQuery>();
        services.AddScoped<ListDebugSystemLogsQuery>();

        if (settings.IsActive)
        {
            // Stateless: mỗi request HTTP tự đủ, không giữ phiên trong bộ nhớ ⇒ tool chạy trong scope DI
            // của chính request đó (DbContext scoped như controller), và app khởi động lại không làm hỏng client.
            services.AddMcpServer(options => options.ServerInfo = new() { Name = "icogenerator-debug", Version = "1.0" })
                .WithHttpTransport(options => options.Stateless = true)
                .WithTools<DebugMcpTools>();
        }

        return services;
    }

    // Trang User Roles: gọi REST API quản trị của Bosch IdentityServer để gán/thu hồi role cho user.
    // IdentityServerService scoped (đọc IHttpContextAccessor để lấy access_token của phiên hiện tại). Named
    // HttpClient bỏ qua kiểm tra chứng chỉ vì IS4 nội bộ Bosch dùng chứng chỉ tự ký (như mẫu Bosch).
    private static IServiceCollection AddUserRoleServices(this IServiceCollection services)
    {
        services.AddHttpClient(IdentityServerService.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback =
                    HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
            });
        services.AddScoped<IdentityServerService>();
        return services;
    }

    private static IServiceCollection AddFeedbackUseCases(this IServiceCollection services)
    {
        // Store Scoped vì phụ thuộc WorkspacePathResolver (Scoped) — singleton ở đây là captive dependency.
        services.AddScoped<FeedbackAttachmentStore>();
        services.AddScoped<GetFeedbackPageQuery>();
        services.AddScoped<SubmitFeedbackUseCase>();
        services.AddScoped<UpdateFeedbackStatusUseCase>();
        services.AddScoped<GetFeedbackAttachmentQuery>();
        services.AddScoped<DeleteFeedbackUseCase>();
        return services;
    }

    private static IServiceCollection AddNotificationServices(this IServiceCollection services, IConfiguration configuration)
    {
        // Ghi thông báo (dùng bởi worker) + đọc/đánh dấu (dùng bởi controller). Tất cả scoped vì phụ thuộc DbContext.
        services.AddScoped<INotificationService, NotificationService>();
        services.AddScoped<GetNotificationsQuery>();
        services.AddScoped<MarkNotificationReadUseCase>();
        services.AddScoped<MarkAllNotificationsReadUseCase>();
        services.AddScoped<GetNotificationPreferencesQuery>();
        services.AddScoped<UpdateNotificationPreferencesUseCase>();

        // Kênh NGOÀI (Teams/email) — OPT-IN: bind section "Notifications" (mặc định TẮT nên không gửi gì và
        // không có overhead mạng). Teams cần HttpClient (typed client như GitHubPullRequestPublisher); Email
        // dùng SmtpClient của BCL nên chỉ cần singleton. Cả hai self-disable khi thiếu cấu hình.
        var options = configuration.GetSection(NotificationSettings.SectionName).Get<NotificationSettings>() ?? new NotificationSettings();
        services.AddSingleton(options);
        services.AddHttpClient<INotificationChannel, TeamsNotificationChannel>();
        services.AddSingleton<INotificationChannel, EmailNotificationChannel>();
        // Email Server API của Bosch (HTTP): kênh email thay thế khi hạ tầng chỉ mở API thay vì SMTP. Cần
        // HttpClient (typed client như Teams); self-disable khi thiếu BaseUrl/ApiKey/FromEmail.
        services.AddHttpClient<INotificationChannel, BoschEmailServerNotificationChannel>();
        return services;
    }

    private static IServiceCollection AddPromptServices(this IServiceCollection services)
    {
        services.AddScoped<PromptTemplateService>();
        // Bản prompt chỉnh runtime (Prompt Studio) ghi đè nội dung file: provider scoped (DbContext),
        // cache các bản active nằm trong IMemoryCache (singleton) nên vẫn một query mỗi 30s cho cả tiến trình.
        services.AddScoped<IPromptOverrideProvider, DbPromptOverrideProvider>();
        // Danh mục file .md dưới /Prompts (dùng bởi Prompt Studio + scenario eval): quét đĩa một lần ⇒ singleton.
        services.AddSingleton<PromptFileCatalog>();
        return services;
    }

    private static IServiceCollection AddBudgetServices(this IServiceCollection services)
    {
        // Trần USD đọc từ IConfiguration (appsettings.json nạp reloadOnChange). Scoped — KHÔNG singleton — để
        // mỗi scope dựng lại policy từ config hiện hành: admin đổi trần ở trang Settings là có hiệu lực ngay ở
        // lời gọi kế, không cần restart. Rẻ (4 lần GetValue). Guard cần DbContext scoped để cộng chi phí.
        services.AddScoped<BudgetPolicy>();
        services.AddScoped<IBudgetGuard, BudgetGuard>();
        return services;
    }

    private static IServiceCollection AddLlmServices(this IServiceCollection services, IConfiguration configuration)
    {
        // Toàn bộ section "Llm" đọc MỘT lần vào LlmSettings (deadline lời gọi, deadline Test Connection,
        // proxy) — trước đây mỗi service tự đọc kèm hằng mặc định riêng nên rất dễ lệch nhau. Proxy phải
        // có giá trị ngay tại đây để cấu hình handler, nên bind sớm rồi đăng ký chính đối tượng đó.
        var llmSettings = new LlmSettings(configuration);
        services.AddSingleton(llmSettings);

        // Patches outgoing LLM bodies per target API: the non-standard "thinking" field for OpenAI-compatible
        // endpoints (never for the official OpenAI API, which 400s on it), plus OpenAI's prompt-cache fields.
        services.AddTransient<LlmRequestCompatibilityHandler>();

        // Two pooled clients (direct for localhost, proxied). Timeout is infinite: the per-call deadline
        // is enforced by LlmClient's linked CancellationToken, not by HttpClient/the SDK.
        services.AddHttpClient(OpenAIChatClientFactory.DirectClientName)
            .ConfigureHttpClient(c => c.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                UseProxy = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5)
            })
            .AddHttpMessageHandler<LlmRequestCompatibilityHandler>();

        services.AddHttpClient(OpenAIChatClientFactory.ProxiedClientName)
            .ConfigureHttpClient(c => c.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                // When the proxy is disabled (e.g. at home) this client falls back to a direct connection.
                UseProxy = llmSettings.ProxyEnabled,
                // Địa chỉ + credential + danh sách bypass dựng ở LlmProxy (có test) — xem file đó để biết
                // vì sao hai thứ sau không thể là một dòng khởi tạo ở đây.
                Proxy = LlmProxy.Create(llmSettings),
                PooledConnectionLifetime = TimeSpan.FromMinutes(5)
            })
            .AddHttpMessageHandler<LlmRequestCompatibilityHandler>();

        // Builds a Microsoft.Extensions.AI IChatClient per AiModel; depends only on the singleton
        // IHttpClientFactory (+ ILoggerFactory cho log từng lần thử / prompt cache), so it is safe to register
        // as a singleton.
        services.AddSingleton<IChatClientFactory>(sp =>
            new OpenAIChatClientFactory(sp.GetRequiredService<IHttpClientFactory>(), llmSettings,
                loggerFactory: sp.GetRequiredService<ILoggerFactory>()));
        services.AddScoped<IModelCallLogger, ModelCallLogger>();
        // Lưu/tìm lại ảnh đã gửi kèm một lời gọi model (màn Model Invocation Detail). Không giữ trạng thái
        // gì, nhưng phải Scoped vì WorkspacePathResolver là Scoped — singleton ở đây là captive dependency
        // và ValidateScopes chặn ngay lúc khởi động.
        services.AddScoped<ModelCallImageStore>();
        // Lời gọi thử của nút "Test Connection" (trang Models): chỉ cần factory + settings nên là singleton.
        services.AddSingleton<IModelConnectionTester, ModelConnectionTester>();
        // Nút "Test Prompt Caching" — cùng kiểu với tester trên.
        services.AddSingleton<IPromptCacheTester, PromptCacheTester>();
        services.AddScoped<ILlmClient, LlmClient>();
        // Suất model dùng chung (màn AI Models): đọc AppDbContext nên Scoped.
        services.AddScoped<ModelSlotResolver>();
        return services;
    }

    private static IServiceCollection AddArtifactServices(this IServiceCollection services)
    {
        services.AddScoped<IProjectArtifactCatalog, ProjectArtifactCatalog>();
        services.AddScoped<IArtifactStorage, LocalArtifactStorage>();
        services.AddScoped<WorkspacePathResolver>();
        services.AddScoped<ImplementationSourcePackager>();
        services.AddScoped<BoschTemplateSeeder>();
        // Dựng repo đích của dự án (git init/clone + remote + danh tính commit) trước bước Implementation
        // và bước Pull Request — xem ProjectRepositorySeeder.
        services.AddScoped<ProjectRepositorySeeder>();
        return services;
    }

    private static IServiceCollection AddToolServices(this IServiceCollection services)
    {
        services.AddScoped<ToolPolicyService>();
        services.AddScoped<IToolExecutionLogger, ToolExecutionLogger>();
        services.AddScoped<WorkspaceTools>();
        // Bộ tool POC — scoped, dùng CHUNG instance WorkspaceTools (gốc workspace, cancellation) của lượt chạy.
        services.AddScoped<PocTools>();
        // Kiểm tra runtime POC (Chromium headless, Playwright). Singleton để giữ browser dùng chung
        // giữa các vòng audit; fail-open khi môi trường không có browser (xem PlaywrightPocRuntimeChecker).
        services.AddSingleton<PlaywrightPocRuntimeChecker>();
        services.AddSingleton<IPocRuntimeChecker>(sp => sp.GetRequiredService<PlaywrightPocRuntimeChecker>());
        // Cùng MỘT instance với checker: nút Test Environment phải hỏi đúng browser (và đúng lỗi đã cache) mà
        // audit POC đang dùng, không phải một bản khởi động riêng.
        services.AddSingleton<IPocBrowserProbe>(sp => sp.GetRequiredService<PlaywrightPocRuntimeChecker>());
        services.AddSingleton<IGeneratedAppBrowser>(sp => sp.GetRequiredService<PlaywrightPocRuntimeChecker>());
        // Kiểm/tự tải Chromium ngay lúc khởi động thay vì đợi vòng audit POC đầu tiên (Poc:RuntimeCheck:WarmUpOnStartup).
        services.AddHostedService<PocBrowserWarmup>();
        // Tầng Visual QA: agent UI/UX (vision) chấm ảnh chụp POC; scoped vì dùng DbContext + LLM. Fail-open
        // khi chưa cấu hình agent UI/UX vision (xem PocVisualReviewer).
        services.AddScoped<PocVisualReviewer>();
        services.AddScoped<CommandTools>();
        services.AddScoped<GitTools>();

        // PR publisher: typed HttpClient gọi GitHub REST API để TẠO PR thật khi dự án có Git token và remote
        // là github.com; nếu không, GitTools.OpenPullRequest fallback về link compare.
        // GitHub API bắt buộc User-Agent; Accept/version theo khuyến nghị GitHub.
        services.AddHttpClient<IPullRequestPublisher, GitHubPullRequestPublisher>(c =>
        {
            c.BaseAddress = new Uri("https://api.github.com/");
            c.DefaultRequestHeaders.UserAgent.ParseAdd("ICOGenerator");
            c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            c.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        });
        services.AddScoped<ToolDiscoveryService>();
        services.AddScoped<IToolRegistry, ToolRegistry>();
        // Cổng biên dịch của bước Implementation: chạy build thật trên code vừa sinh rồi tự kết luận.
        // Scoped vì dùng chung instance CommandTools/WorkspaceTools (đang giữ workspace) của lượt chạy.
        services.AddScoped<ImplementationBuildVerifier>();
        services.AddScoped<DeliveryGateNotices>();
        // Sau khi biên dịch sạch: khởi động ứng dụng vừa sinh và lái bộ kịch bản nghiệm thu trên nó.
        services.AddScoped<GeneratedAppRuntimeVerifier>();
        return services;
    }

    private static IServiceCollection AddAgentRuntime(this IServiceCollection services)
    {
        services.AddScoped<AgentPromptBuilder>();
        services.AddScoped<AgentRunService>();
        // Singleton: không giữ state, và tự mở scope/DbContext riêng cho mỗi lần đọc-ghi (xem lớp).
        services.AddSingleton<AgentRunCheckpointStore>();
        return services;
    }

    private static IServiceCollection AddRequirementServices(this IServiceCollection services)
    {
        // Ba use case của luồng BA (chat / draft Product Brief / tài liệu sau Approve) + các mảnh dùng
        // chung (resolver agent, ghi lượt hội thoại) — tách từ BARequirementService cũ. Cổng readiness
        // (RequirementReadinessGate) giờ là hàm tất định trên bản đồ bao phủ, không cần DI.
        services.AddScoped<BAChatService>();
        // Sổ theo dõi các lượt BA đang chạy dở trong tiến trình (chỉ trong bộ nhớ, không trạng thái theo
        // request) ⇒ singleton: ChatStream ghi dấu, ChatReplyStatus đọc để biết một lượt đang chờ là còn
        // sống hay đã chết.
        services.AddSingleton<BAChatTurnTracker>();
        services.AddScoped<ProductBriefDraftService>();
        services.AddScoped<RequirementDocsService>();
        services.AddScoped<BAAgentResolver>();
        services.AddScoped<BAConversationLog>();
        services.AddScoped<RequirementPromptBuilder>();
        services.AddScoped<RequirementResponseParser>();
        services.AddScoped<BAChatReplyParser>();
        services.AddScoped<RequirementDocumentGenerator>();
        // Diff thuần in-memory, stateless ⇒ singleton (như các policy/store stateless khác).
        services.AddSingleton<DocumentDiffService>();
        services.AddScoped<ProjectSourceIngestor>();
        services.AddScoped<SourceContextBuilder>();
        services.AddScoped<ConversationMemoryService>();
        services.AddScoped<UserMemoryService>();
        services.AddScoped<ChecklistGapMemoryService>();
        services.AddScoped<ChecklistNoteStore>();
        // Lượt trọng tài của buổi phỏng vấn: một lời gọi LLM ngắn phán các câu hỏi về NGHĨA (hỏi lại, chip
        // rỗng, câu hỏi tồn đọng đã chết) thay cho các bảng cụm từ tiếng Việt. BAChatService và
        // RequirementCoverageService nhận nó qua tham số TUỲ CHỌN — quên đăng ký ở đây thì không lỗi lúc
        // chạy mà các phanh ấy lặng lẽ chỉ còn phần khớp nguyên văn.
        services.AddScoped<InterviewJudge>();
        services.AddScoped<RequirementCoverageService>();
        // Khung 11 nhóm rỗng cho panel tiến độ lúc dự án chưa có bản đồ — scoped theo PromptTemplateService
        // (bản prompt có thể bị Prompt Studio ghi đè trong DB, nên khung phải đọc lại mỗi request).
        services.AddScoped<CoverageChecklist>();
        // Bảng báo cáo được ráp ngầm ở đầu lượt chat (khi nhóm «Báo cáo / thống kê» vừa [RÕ]). Bảng luồng, bản
        // thiết kế UX (danh mục tác vụ + màn hình + điều hướng, kèm lint và vòng phản biện) và bảng phân quyền trên
        // các tác vụ đó chạy ở bước "Write Requirement" qua DesignPreparationService — người dùng không rà chúng
        // trong chat.
        services.AddScoped<FlowMapDraftService>();
        services.AddScoped<ReportMapDraftService>();
        // Lượt mô hình dữ liệu (các trường của từng đối tượng) chạy bên trong UxDesignService.PrepareAsync.
        services.AddScoped<UxDataModelService>();
        services.AddScoped<UxDesignService>();
        services.AddScoped<PermissionMatrixDraftService>();
        services.AddScoped<DesignPreparationService>();
        services.AddScoped<UatScenarioService>();
        // Đóng dấu phiên bản Brief lên ghi chú (một chỗ duy nhất giữ quy tắc đánh số V{n}).
        services.AddScoped<BriefVersionResolver>();
        services.AddScoped<PocFeedbackMemoryService>();
        // Quy ước trình bày của CHÍNH dự án (khác PocFeedbackMemoryService — vốn bồi cho các dự án sau):
        // thứ duy nhất chở góp ý giao diện đã được chấp nhận qua một vòng dựng lại POC.
        services.AddScoped<PocUiConventionService>();
        // Ghi chú chỉnh trình bày bị hoãn khi cùng lượt có ghi chú gửi về Requirement — vòng dựng mới bản
        // demo kế tiếp đọc chúng vào prompt thay vì bắt người dùng nhớ gửi lại.
        services.AddScoped<PocDeferredFeedbackService>();
        // Đường học thứ tư — KHÔNG cho BA: nhận xét ở cổng duyệt của pipeline giao hàng thành bài học cho
        // vai đã chạy bước đó (Technical Lead / Developer / Tester). Xem StageRevisionMemoryService.
        services.AddScoped<StageRevisionMemoryService>();
        // Gộp các mục trùng ý của một bucket checklist khi đã tích đủ mục chưa xét — chạy cuối mỗi lần drain.
        // Xem ChecklistConsolidationService.
        services.AddScoped<ChecklistConsolidationService>();
        // Cửa duy nhất chạy các đường học ở trên: cổng duyệt chỉ ghi hàng đợi, AgentTaskWorker gọi vào đây
        // khi nhận task kế của dự án. Xem RequirementMemoryHarvester.
        services.AddScoped<RequirementMemoryHarvester>();
        services.AddScoped<ProductBriefReviewParser>();
        // Cây orgUnit (đi ngược tới department) — nguồn duy nhất của phép roll-up phòng ban, dùng bởi ghi
        // chú "đơn vị yêu cầu", bucket checklist học được và trang Usage. Scoped vì dùng DbContext; cây
        // dựng xong nằm trong IMemoryCache (singleton) nên cả tiến trình chỉ đọc bảng một lần mỗi giờ.
        services.AddScoped<OrgChartProvider>();
        // Bối cảnh tổ chức Bosch render từ OrgUnits/Associates cho prompt BA (chat + soạn tài liệu).
        // Scoped vì dùng DbContext; bản render dùng chung nằm trong IMemoryCache (singleton) nên vẫn
        // chỉ tốn một lần dựng mỗi giờ cho cả tiến trình.
        services.AddScoped<OrganizationContextService>();
        return services;
    }

    // Đồng bộ OrgUnits/Associates từ employee-api mỗi ngày bằng Hangfire (xem OrganizationSyncJob). Job lưu
    // chung DB SQL Server (Hangfire tự tạo schema HangFire); chế độ Sqlite (dev/CI) không có SQL Server nên
    // dùng bộ nhớ trong — job mất khi tắt app, chấp nhận được vì lịch được đăng ký lại mỗi lần khởi động.
    private static IServiceCollection AddOrganizationSyncServices(this IServiceCollection services, IConfiguration configuration, string? connectionString)
    {
        var settings = configuration.GetSection(EmployeeApiSettings.SectionName).Get<EmployeeApiSettings>()
            ?? new EmployeeApiSettings();
        services.AddSingleton(settings);

        services.AddHttpClient(ClientCredentialTokenProvider.HttpClientName);
        services.AddSingleton<ClientCredentialTokenProvider>();
        services.AddTransient<EmployeeApiTokenHandler>();
        services.AddHttpClient<IEmployeeApiClient, EmployeeApiClient>(client =>
            {
                // Path trong cấu hình là tương đối ⇒ BaseAddress phải kết thúc bằng '/', nếu không Uri bỏ mất
                // đoạn cuối (".../employee-api" + "api/Departments" thành ".../api/Departments").
                if (!string.IsNullOrWhiteSpace(settings.BaseURL))
                    client.BaseAddress = new Uri(settings.BaseURL.TrimEnd('/') + "/");
                client.Timeout = TimeSpan.FromMinutes(5);
            })
            .AddHttpMessageHandler<EmployeeApiTokenHandler>();

        services.AddScoped<OrgUnitSyncService>();
        services.AddScoped<AssociateSyncService>();
        services.AddScoped<OrganizationSyncJob>();

        services.AddHangfire(hangfire =>
        {
            hangfire
                .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
                .UseSimpleAssemblyNameTypeSerializer()
                .UseRecommendedSerializerSettings();
            if (string.IsNullOrWhiteSpace(connectionString))
                hangfire.UseInMemoryStorage();
            else
                hangfire.UseSqlServerStorage(connectionString, new SqlServerStorageOptions { PrepareSchemaIfNecessary = true });
        });
        // Chỉ có một loại job chạy mỗi ngày một lần — mặc định (20 worker) là thừa.
        services.AddHangfireServer(options => options.WorkerCount = 2);
        return services;
    }

    private static IServiceCollection AddWorkflowServices(this IServiceCollection services, IConfiguration configuration)
    {
        // Định dạng dựng POC (html | spec) và nguồn bản thiết kế UX của bước POC — xem PocSettings, PocBlueprintSource.
        services.Configure<PocSettings>(configuration.GetSection(PocSettings.SectionName));
        services.AddScoped<ICOGenerator.Services.Poc.Spec.PocBlueprintSource>();
        // Gói bàn giao POC cho dev/BA (đặc tả UI, token, bản đồ component) — chốt khi duyệt cổng POC.
        services.AddScoped<ICOGenerator.Services.Poc.Handoff.PocHandoffService>();
        services.AddScoped<IWorkflowOrchestrator, WorkflowOrchestrator>();
        services.AddScoped<WorkflowTaskPromptBuilder>();
        services.AddSingleton<IWorkflowProgressReporter, WorkflowProgressReporter>();
        services.AddHostedService<AgentTaskWorker>();
        // Phần việc riêng của từng loại task (TaskHandlers/), keyed theo AgentTaskType: worker resolve theo
        // task.Type, loại không có ở đây đi AgentRunTaskHandler (một lượt agent theo prompt của bước).
        services.AddScoped<DeliveryPipelineAdvancer>();
        services.AddScoped<AgentRunTaskHandler>();
        services.AddKeyedScoped<IAgentTaskHandler, RequirementDraftTaskHandler>(AgentTaskType.RequirementAnalysis);
        services.AddKeyedScoped<IAgentTaskHandler, AiDesignSpecTaskHandler>(AgentTaskType.AiDesignSpec);
        services.AddKeyedScoped<IAgentTaskHandler, TechnicalDocsTaskHandler>(AgentTaskType.TechnicalDocs);
        // Biến thể POC thử model: runner scoped (DbContext + WorkspaceTools của chính lượt chạy), kho tiến độ
        // singleton (worker ghi, query đọc), worker nền tách khỏi AgentTaskWorker — lượt thử không thuộc run nào.
        services.AddScoped<PocVariantRunner>();
        services.AddSingleton<PocVariantProgress>();
        services.AddHostedService<PocVariantWorker>();
        return services;
    }

    private static IServiceCollection AddTemplateServices(this IServiceCollection services)
    {
        services.AddScoped<RequirementTemplateService>();
        services.AddScoped<DocxTemplateWriter>();
        return services;
    }
}
