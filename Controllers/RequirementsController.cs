using ICOGenerator.Localization;
using System.Text.Json;
using System.Threading.Channels;
using ICOGenerator.Application.Agents;
using ICOGenerator.Application.Projects;
using ICOGenerator.Application.Requirements;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Budget;
using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Security;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using ICOGenerator.Application.Poc;
using ICOGenerator.Application.Documents;
using ICOGenerator.Application.Workflows;
using ICOGenerator.Services.Requirements.Chat;
using ICOGenerator.Services.Requirements.Sources;
using ICOGenerator.Web.Filters;

namespace ICOGenerator.Controllers;

// Mặc định cả controller chỉ cần quyền xem; các action thay đổi dữ liệu/workflow yêu cầu RequirementsManage.
// Màn Requirements là màn DUY NHẤT nói tiếng Việt (chat BA với người dùng nghiệp vụ) — cả app còn lại tiếng
// Anh. Xem docs/architecture.md, mục ngôn ngữ giao diện.
[RequirePermission(AppPermission.RequirementsView)]
[UiLanguage(Loc.SourceLanguage)]
public class RequirementsController : Controller
{
    private readonly GetRequirementWorkspaceQuery _getRequirementWorkspaceQuery;
    private readonly GenerateRequirementDraftUseCase _generateRequirementDraftUseCase;
    private readonly ChatWithBAUseCase _chatWithBAUseCase;
    private readonly RetryBAChatTurnUseCase _retryBAChatTurnUseCase;
    private readonly EditLastBAChatMessageUseCase _editLastBAChatMessageUseCase;
    private readonly RegenerateBAChatReplyUseCase _regenerateBAChatReplyUseCase;
    private readonly GetBAChatReplyStateQuery _getBAChatReplyStateQuery;
    private readonly AcknowledgeSourcesUseCase _acknowledgeSourcesUseCase;
    private readonly ApproveRequirementUseCase _approveRequirementUseCase;
    private readonly GetDocumentDownloadQuery _getDocumentDownloadQuery;
    private readonly GetWorkflowStatusQuery _getWorkflowStatusQuery;
    private readonly StreamWorkflowProgressQuery _streamWorkflowProgressQuery;
    private readonly GetDocumentPreviewQuery _getDocumentPreviewQuery;
    private readonly GetBriefVisualQuery _getBriefVisualQuery;
    private readonly StartNewChatUseCase _startNewChatUseCase;
    private readonly UploadProjectSourceUseCase _uploadProjectSourceUseCase;
    private readonly DeleteProjectSourceUseCase _deleteProjectSourceUseCase;
    private readonly GetDocumentRevisionsQuery _getDocumentRevisionsQuery;
    private readonly GetDocumentRevisionDiffQuery _getDocumentRevisionDiffQuery;
    private readonly GetSourceFileContentQuery _getSourceFileContentQuery;
    private readonly ReviseBriefFromNotesUseCase _reviseBriefFromNotesUseCase;
    private readonly RetryWorkflowUseCase _retryWorkflowUseCase;
    private readonly ConfirmSourceColumnMapUseCase _confirmSourceColumnMapUseCase;
    private readonly ConfirmPermissionMatrixUseCase _confirmPermissionMatrixUseCase;
    private readonly GetPermissionMatrixQuery _getPermissionMatrixQuery;
    private readonly ConfirmDataModelUseCase _confirmDataModelUseCase;
    private readonly ChangeScreenPatternUseCase _changeScreenPatternUseCase;
    private readonly GetDataModelQuery _getDataModelQuery;
    private readonly BAChatTurnTracker _chatTurnTracker;
    private readonly PocAcceptanceGate _pocAcceptanceGate;
    private readonly IProjectAccessGuard _projectAccessGuard;
    private readonly ILogger<RequirementsController> _logger;

    // SSE frames are hand-serialized, so match the camelCase the polling JSON (and client) already use.
    private static readonly JsonSerializerOptions SseJsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    // Nhịp gửi frame "ping" trong lúc lượt chat chạy. Phải NGẮN hơn nhiều so với ngưỡng phát hiện stream
    // treo phía client (STREAM_IDLE_TIMEOUT_MS trong requirements.js) để một nhịp lỡ không bị hiểu nhầm
    // là mất kết nối.
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(10);

    public RequirementsController(
       GetRequirementWorkspaceQuery getRequirementWorkspaceQuery,
       GenerateRequirementDraftUseCase generateRequirementDraftUseCase,
       ChatWithBAUseCase chatWithBAUseCase,
       RetryBAChatTurnUseCase retryBAChatTurnUseCase,
       EditLastBAChatMessageUseCase editLastBAChatMessageUseCase,
       RegenerateBAChatReplyUseCase regenerateBAChatReplyUseCase,
       GetBAChatReplyStateQuery getBAChatReplyStateQuery,
       AcknowledgeSourcesUseCase acknowledgeSourcesUseCase,
       ApproveRequirementUseCase approveRequirementUseCase,
       GetDocumentDownloadQuery getDocumentDownloadQuery,
       GetWorkflowStatusQuery getWorkflowStatusQuery,
       StreamWorkflowProgressQuery streamWorkflowProgressQuery,
       GetDocumentPreviewQuery getDocumentPreviewQuery,
       GetBriefVisualQuery getBriefVisualQuery,
       StartNewChatUseCase startNewChatUseCase,
       UploadProjectSourceUseCase uploadProjectSourceUseCase,
       DeleteProjectSourceUseCase deleteProjectSourceUseCase,
       GetDocumentRevisionsQuery getDocumentRevisionsQuery,
       GetDocumentRevisionDiffQuery getDocumentRevisionDiffQuery,
       GetSourceFileContentQuery getSourceFileContentQuery,
       ReviseBriefFromNotesUseCase reviseBriefFromNotesUseCase,
       RetryWorkflowUseCase retryWorkflowUseCase,
       ConfirmSourceColumnMapUseCase confirmSourceColumnMapUseCase,
       ConfirmPermissionMatrixUseCase confirmPermissionMatrixUseCase,
       GetPermissionMatrixQuery getPermissionMatrixQuery,
       ConfirmDataModelUseCase confirmDataModelUseCase,
       ChangeScreenPatternUseCase changeScreenPatternUseCase,
       GetDataModelQuery getDataModelQuery,
       BAChatTurnTracker chatTurnTracker,
       PocAcceptanceGate pocAcceptanceGate,
       IProjectAccessGuard projectAccessGuard,
       ILogger<RequirementsController> logger)
    {
        _getRequirementWorkspaceQuery = getRequirementWorkspaceQuery;
        _generateRequirementDraftUseCase = generateRequirementDraftUseCase;
        _chatWithBAUseCase = chatWithBAUseCase;
        _retryBAChatTurnUseCase = retryBAChatTurnUseCase;
        _editLastBAChatMessageUseCase = editLastBAChatMessageUseCase;
        _regenerateBAChatReplyUseCase = regenerateBAChatReplyUseCase;
        _getBAChatReplyStateQuery = getBAChatReplyStateQuery;
        _acknowledgeSourcesUseCase = acknowledgeSourcesUseCase;
        _approveRequirementUseCase = approveRequirementUseCase;
        _getDocumentDownloadQuery = getDocumentDownloadQuery;
        _getWorkflowStatusQuery = getWorkflowStatusQuery;
        _streamWorkflowProgressQuery = streamWorkflowProgressQuery;
        _getDocumentPreviewQuery = getDocumentPreviewQuery;
        _getBriefVisualQuery = getBriefVisualQuery;
        _startNewChatUseCase = startNewChatUseCase;
        _uploadProjectSourceUseCase = uploadProjectSourceUseCase;
        _deleteProjectSourceUseCase = deleteProjectSourceUseCase;
        _getDocumentRevisionsQuery = getDocumentRevisionsQuery;
        _getDocumentRevisionDiffQuery = getDocumentRevisionDiffQuery;
        _getSourceFileContentQuery = getSourceFileContentQuery;
        _reviseBriefFromNotesUseCase = reviseBriefFromNotesUseCase;
        _retryWorkflowUseCase = retryWorkflowUseCase;
        _confirmSourceColumnMapUseCase = confirmSourceColumnMapUseCase;
        _confirmPermissionMatrixUseCase = confirmPermissionMatrixUseCase;
        _getPermissionMatrixQuery = getPermissionMatrixQuery;
        _confirmDataModelUseCase = confirmDataModelUseCase;
        _changeScreenPatternUseCase = changeScreenPatternUseCase;
        _getDataModelQuery = getDataModelQuery;
        _chatTurnTracker = chatTurnTracker;
        _pocAcceptanceGate = pocAcceptanceGate;
        _projectAccessGuard = projectAccessGuard;
        _logger = logger;
    }

    // CHỈ CHỦ PROJECT GHI ĐƯỢC VÀO HỘI THOẠI BA. [RequireProjectAccess] cho người có ProjectsViewAll
    // (Admin/TeamDev…) vào trang của project bất kỳ — họ vẫn XEM được hội thoại, nhưng dù được gán đủ mọi
    // quyền cũng không chat thay chủ. Áp cho đúng bốn cửa ghi vào transcript — cùng phạm vi với khoá nghiệm
    // thu: ChatStream (gửi/thử lại/sửa/soạn lại), UploadSource (📎), ReviseBrief (ghi chú trên Brief), NewChat.
    private Task<bool> IsChatOwnerAsync(Guid projectId) =>
        _projectAccessGuard.IsProjectOwnerAsync(User, projectId, HttpContext.RequestAborted);

    private static string ChatOwnerOnlyMessage => Loc.T("RequirementsController.ChatOwnerOnly");

    // Mọi action của controller này đều thao tác trong phạm vi MỘT project/tài liệu nên đều mang
    // [RequireProjectAccess] — chặn truy cập chéo (user thường chỉ được đụng project mình tạo; xem
    // IProjectAccessGuard). Trả về giống hệt trường hợp "không tồn tại" để không xác nhận sự tồn tại
    // của project với người ngoài.

    [RequireProjectAccess(Denial = ProjectAccessDenial.RedirectToProjects)]
    public async Task<IActionResult> Index(Guid projectId, string? version = null)
    {
        var result = await _getRequirementWorkspaceQuery.ExecuteAsync(projectId, version);
        if (result == null)
            return RedirectToAction("Index", "Projects");

        // Người xem chéo (ProjectsViewAll) vào được trang nhưng chỉ ĐỌC hội thoại — xem IsChatOwnerAsync.
        return View(result with { CanChat = await IsChatOwnerAsync(projectId) });
    }

    // Chat BA dạng STREAMING — đường ghi DUY NHẤT của khung chat: một request POST xử lý trọn lượt chat
    // và trả Server-Sent Events — trạng thái ("BA đang soạn…"), token "đang gõ" (đã lọc cú pháp JSON),
    // và frame done mang bản chốt (reply + suggestions + cờ mời Write Requirement) để client render tại
    // chỗ, không reload trang.
    // Dùng fetch + đọc ReadableStream phía client (EventSource không POST được); antiforgery đi theo
    // FormData như postback thường nên AutoValidateAntiforgeryToken toàn cục vẫn phủ.
    // KHÔNG có đường postback song song: lượt chat chạy với CancellationToken.None nên một cú POST thứ
    // hai cho cùng câu hỏi (client bỏ cuộc vì proxy đệm response) sẽ nhân đôi lượt user + lời gọi LLM.
    // Client hỏng stream thì reload — nháp "đã gửi" và ChatReplyStatus lo phần phục hồi.
    // retry=true: "thử lại" lượt BA vừa lỗi LLM — xóa lượt lỗi cuối rồi chạy lại trên transcript hiện
    // có (message bị bỏ qua, KHÔNG ghi thêm lượt user). Cùng một đường SSE để mọi frame (status/token/
    // done) hành xử y hệt một lượt chat thường.
    // regenerate=true: "↻ thử lại" trên bong bóng người dùng — SOẠN LẠI câu trả lời cho lượt user cuối
    // (xóa câu trả lời cũ dù nó lành lặn, câu hỏi giữ nguyên). Cùng nhóm với retry ở mọi mối bận tâm cấp
    // controller (không cần message, phải giành chỗ độc quyền vì nó chạy lại một lượt ĐÃ CÓ trong hội
    // thoại), chỉ khác ở use case được gọi.
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequirePermission(AppPermission.RequirementsManage)]
    // Chặn trước khi mở stream: client thấy !response.ok, reload rồi rơi vào đúng cổng duyệt của Index.
    [RequireProjectAccess]
    public async Task ChatStream(Guid projectId, string message, bool retry = false, bool edit = false, bool regenerate = false)
    {
        // Hai nút chạy lại một lượt ĐÃ NẰM trong hội thoại — chúng chia nhau mọi luật cấp controller bên
        // dưới, nên gọi tên nhóm đó một lần ở đây thay vì lặp `retry || regenerate` ở ba chỗ.
        var rerunsExistingTurn = retry || regenerate;

        // CHỈ CHỦ PROJECT được chat — chặn trước khi mở stream (403 chứ không phải frame done, cùng lý do
        // với khoá nghiệm thu ngay dưới).
        if (!await IsChatOwnerAsync(projectId))
        {
            Response.StatusCode = StatusCodes.Status403Forbidden;
            Response.ContentType = "text/plain; charset=utf-8";
            await Response.WriteAsync(ChatOwnerOnlyMessage, HttpContext.RequestAborted);
            return;
        }

        // KHOÁ SAU NGHIỆM THU: bản demo đã được "Approve POC" thì hội thoại đứng yên cho tới khi người
        // dùng bấm "Withdraw Approve" (xem PocAcceptanceGate). Chặn TRƯỚC khi mở stream — trả 409 chứ
        // không phải một frame done, vì client coi mọi frame done là "lượt đã chạy" và sẽ ghi nó vào màn hình.
        if (await _pocAcceptanceGate.IsLockedAsync(projectId, HttpContext.RequestAborted))
        {
            Response.StatusCode = StatusCodes.Status409Conflict;
            Response.ContentType = "text/plain; charset=utf-8";
            await Response.WriteAsync(PocAcceptanceGate.LockedMessage, HttpContext.RequestAborted);
            return;
        }

        Response.StatusCode = 200;
        Response.ContentType = "text/event-stream";
        Response.Headers.CacheControl = "no-cache";
        Response.Headers["X-Accel-Buffering"] = "no";
        HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        // Callback token/status đến từ vòng stream LLM (đồng bộ) nên không ghi thẳng response được:
        // đẩy qua channel không giới hạn (TryWrite không block), vòng dưới đọc ra và ghi SSE frame.
        var channel = Channel.CreateUnbounded<object>();

        // Nhịp tim: một frame "ping" đều đặn trong lúc BA làm việc. Giữa "BA đang soạn câu trả lời…" và
        // frame done có thể là cả một lời gọi LLM dài mà KHÔNG có token nào (đường structured output không
        // stream) — không có nhịp tim thì client không phân biệt được "đang chờ" với "kết nối đã chết",
        // và proxy/ load balancer cũng hay tự cắt kết nối im lặng lâu. Client dựa vào nhịp này để phát
        // hiện stream treo (xem STREAM_IDLE_TIMEOUT_MS trong requirements.js) thay vì quay spinner mãi.
        using var heartbeatCts = new CancellationTokenSource();

        // Chạy lượt chat với CancellationToken.None: người dùng đóng tab giữa chừng thì turn vẫn chạy
        // trọn và lưu DB (lượt user đã lưu trước khi gọi LLM — bỏ ngang sẽ để hội thoại "cụt" không có
        // trả lời). Việc GHI response mới theo RequestAborted.
        var chatTask = RunChatAsync();
        var heartbeatTask = SendHeartbeatAsync(heartbeatCts.Token);

        var aborted = HttpContext.RequestAborted;
        var clientGone = false;

        await foreach (var ev in channel.Reader.ReadAllAsync(CancellationToken.None))
        {
            if (clientGone)
                continue; // vẫn drain channel cho chatTask chạy nốt, chỉ thôi ghi response

            try
            {
                await Response.WriteAsync($"data: {JsonSerializer.Serialize(ev, SseJsonOptions)}\n\n", aborted);
                await Response.Body.FlushAsync(aborted);
            }
            catch (OperationCanceledException)
            {
                clientGone = true;
            }
        }

        await chatTask; // mọi lỗi đã được gói thành frame done bên trong — await chỉ để không bỏ rơi task
        await heartbeatTask; // đã bị hủy ở cuối RunChatAsync — await để không bỏ rơi task

        if (!clientGone)
        {
            try
            {
                await Response.WriteAsync("event: end\ndata: {}\n\n", aborted);
                await Response.Body.FlushAsync(aborted);
            }
            catch (OperationCanceledException) { }
        }

        async Task SendHeartbeatAsync(CancellationToken ct)
        {
            try
            {
                using var timer = new PeriodicTimer(HeartbeatInterval);
                while (await timer.WaitForNextTickAsync(ct))
                    channel.Writer.TryWrite(new { type = "ping" });
            }
            catch (OperationCanceledException)
            {
                // Lượt chat đã xong — dừng nhịp tim là đúng.
            }
        }

        // Vỏ bọc bảo đảm hai việc LUÔN xảy ra dù lượt chat vỡ kiểu gì: dừng nhịp tim và ĐÓNG channel.
        // Không có nó, một ngoại lệ lọt ra ngoài (vd bước hậu kỳ) sẽ để vòng đọc channel ở trên treo vô
        // hạn — client ngồi nhìn "BA đang soạn câu trả lời…" mà không bao giờ có frame done.
        async Task RunChatAsync()
        {
            // Sổ theo dõi "project này đang có lượt BA chạy dở" — nguồn để ChatReplyStatus phân biệt
            // "BA đang soạn thật" với "lượt trả lời đã chết" thay vì bắt client đoán. Phải bao trọn cả
            // phần hậu kỳ để một tab khác không retry đè lên lượt đang chạy.
            // "Thử lại" giành chỗ ĐỘC QUYỀN: nó chạy lại một lượt đã có trong hội thoại, nên nếu lượt đó
            // thật sự đang được trả lời ở nơi khác thì phải nhường, không thì thành hai câu trả lời cho
            // cùng một câu hỏi. Kiểm tra phải nằm ở ĐÂY (trước khi tự ghi dấu) — bên trong lượt chạy thì
            // không còn phân biệt được dấu của người khác với dấu của chính mình.
            IDisposable? exclusiveTurn = null;
            if (rerunsExistingTurn && !_chatTurnTracker.TryBeginExclusive(projectId, out exclusiveTurn))
            {
                channel.Writer.TryWrite(new
                {
                    type = "done",
                    ok = false,
                    error = Loc.T("RequirementsController.ChatStream")
                });
                heartbeatCts.Cancel();
                channel.Writer.TryComplete();
                return;
            }
            using var turnRegistration = exclusiveTurn ?? _chatTurnTracker.Begin(projectId);

            try
            {
                await RunChatCoreAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "ChatStream crashed outside the turn-processing loop for project {ProjectId}", projectId);
            }
            finally
            {
                heartbeatCts.Cancel();
                channel.Writer.TryComplete();
            }
        }

        async Task RunChatCoreAsync()
        {
            object done;
            try
            {
                if (!rerunsExistingTurn && string.IsNullOrWhiteSpace(message))
                {
                    done = new { type = "done", ok = false, error = Loc.T("RequirementsController.ChatStream.2") };
                }
                else
                {
                    Action<string> onStatus = status => channel.Writer.TryWrite(new { type = "status", text = status });
                    Action<string> onToken = token => channel.Writer.TryWrite(new { type = "token", text = token });
                    // edit: SỬA lượt user vừa gửi (ghi đè nội dung + xóa câu trả lời cũ) rồi trả lời lại,
                    // thay vì thêm một lượt mới — xem BAChatService.EditLastUserTurnAsync.
                    var result = regenerate
                        ? await _regenerateBAChatReplyUseCase.ExecuteAsync(projectId, onStatus, onToken, CancellationToken.None)
                        : retry
                            ? await _retryBAChatTurnUseCase.ExecuteAsync(projectId, onStatus, onToken, CancellationToken.None)
                            : edit
                                ? await _editLastBAChatMessageUseCase.ExecuteAsync(projectId, message, onStatus, onToken, CancellationToken.None)
                                : await _chatWithBAUseCase.ExecuteAsync(projectId, message, onStatus, onToken, CancellationToken.None);
                    done = result.Status switch
                    {
                        ChatWithBAResult.ProjectNotFound => new { type = "done", ok = false, error = Loc.T("RequirementsController.ChatStream.3") },
                        ChatWithBAResult.BaNotConfigured => new
                        {
                            type = "done",
                            ok = false,
                            error = Loc.T("RequirementsController.ChatStream.4")
                        },
                        ChatWithBAResult.NothingToRetry => new
                        {
                            type = "done",
                            ok = false,
                            error = edit
                                ? Loc.T("RequirementsController.ChatStream.5")
                                : regenerate
                                    ? Loc.T("RequirementsController.ChatStream.6")
                                    : Loc.T("RequirementsController.ChatStream.7")
                        },
                        _ => (object)new
                        {
                            type = "done",
                            ok = true,
                            reply = result.Reply,
                            suggestions = result.Suggestions,
                            invitesWriteRequirement = result.InvitesWriteRequirement,
                            // Lượt đáp câu NGOÀI PHẠM VI: client giữ nguyên trạng thái cổng tạo tài liệu
                            // (cặp hỏi–đáp này trong suốt với cổng — xem OffTopicExchange).
                            offTopic = result.OffTopic,
                            suggestionsMultiSelect = result.SuggestionsMultiSelect,
                            // Chip BẤT ĐỒNG: bấm thì mở ô nhập tại chỗ (cùng nhãn server render lúc tải trang).
                            dissentSuggestions = result.DissentSuggestions,
                            // Lượt hỏi MỘT câu MỞ (xin lời kể): không có chip, client đổi gợi ý ở ô nhập
                            // thành lời mời kể tự do.
                            openEnded = result.OpenEnded,
                            // Lượt hỏi GỘP: rỗng ở lượt hỏi một câu. Client dựng thẻ hỏi từ đây, cùng
                            // markup với bản server render lúc tải trang.
                            questions = result.Questions.Select(q => new
                            {
                                group = q.Group,
                                question = q.Question,
                                suggestions = q.Suggestions,
                                multiSelect = q.MultiSelect,
                                openEnded = q.OpenEnded
                            }),
                            coverage = result.Coverage,
                            // Bản đồ bao phủ không gộp được lượt này (đã thử lại) ⇒ panel đang hiện bản
                            // cũ và BA cũng vừa dẫn lượt bằng bản cũ đó. Client cảnh báo ngay trên panel.
                            coverageStale = result.CoverageStale
                        }
                    };
                }
            }
            catch (BudgetExceededException ex)
            {
                done = new { type = "done", ok = false, error = ex.Message };
            }
            catch (Exception ex)
            {
                // Lỗi bất ngờ: response SSE đã bắt đầu nên không còn trang lỗi nào để trả — gói thành
                // frame done (thông điệp chung) cho client hiển thị, chi tiết ghi log. KHÔNG rethrow:
                // ném tiếp chỉ làm Kestrel abort connection sau khi client đã nhận frame lỗi.
                _logger.LogError(ex, "ChatStream failed for project {ProjectId}", projectId);
                done = new { type = "done", ok = false, error = RequirementScreenText.ChatTurnFailed };
            }

            channel.Writer.TryWrite(done);
        }
    }

    // Sau khi tải lại trang (F5) GIỮA lúc BA đang trả lời: lượt user đã lưu nhưng lượt assistant còn đang
    // sinh nền (ChatStream chạy với CancellationToken.None nên vẫn hoàn tất & lưu dù client đã rời đi).
    // Endpoint nhẹ này cho client biết câu trả lời còn "đang chờ" (lượt hội thoại mới nhất là của user)
    // để hiện lại khung "BA đang soạn…" và tự tải lại khi câu trả lời đã được lưu — tránh để bong bóng
    // trả lời "biến mất" sau F5. Kèm cờ "stale" khi lượt chờ đó đã chết hẳn (không còn tiến trình nào
    // chạy nó) để client dừng chờ và mời "Thử lại" thay vì treo mãi ở spinner. Chỉ đọc, không ghi.
    [HttpGet]
    [RequirePermission(AppPermission.RequirementsManage)]
    [RequireProjectAccess]
    public async Task<IActionResult> ChatReplyStatus(Guid projectId)
    {
        var state = await _getBAChatReplyStateQuery.ExecuteAsync(projectId, HttpContext.RequestAborted);
        return Json(new { pending = state.Pending, stale = state.Stale });
    }

    // Upload tài liệu nguồn (ảnh/PDF) cho project. Nâng trần kích thước request để cho phép vài file ảnh/PDF
    // (mặc định Kestrel ~28MB; multipart 128MB) — đặt 60MB cho cả request lẫn multipart body.
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequirePermission(AppPermission.RequirementsManage)]
    [RequestSizeLimit(60_000_000)]
    [RequestFormLimits(MultipartBodyLengthLimit = 60_000_000)]
    [RequireProjectAccess(Denial = ProjectAccessDenial.RedirectToProjects)]
    public async Task<IActionResult> UploadSource(Guid projectId, List<IFormFile> files, string? note = null)
    {
        // Đính kèm tài liệu là nút 📎 NGAY TRONG khung chat và kết thúc bằng một lượt BA đọc/tóm tắt
        // (AcknowledgeSourcesAsync) — cùng phạm vi khoá với ô nhập bên cạnh nó.
        if (!await IsChatOwnerAsync(projectId))
        {
            TempData["Error"] = ChatOwnerOnlyMessage;
            return RedirectToAction(nameof(Index), new { projectId });
        }

        if (await _pocAcceptanceGate.IsLockedAsync(projectId, HttpContext.RequestAborted))
        {
            TempData["Error"] = PocAcceptanceGate.LockedMessage;
            return RedirectToAction(nameof(Index), new { projectId });
        }

        try
        {
            var result = await _uploadProjectSourceUseCase.ExecuteAsync(projectId, files, User.Identity?.Name);

            if (result.Status == UploadProjectSourceStatus.ProjectNotFound)
                return RedirectToAction("Index", "Projects");
            if (result.Status == UploadProjectSourceStatus.NoFiles)
            {
                TempData["Error"] = Loc.T("RequirementsController.UploadSource");
            }
            else
            {
                TempData["SourceUploaded"] = true;
                // Cảnh báo rõ khi PDF là bản scan (không bóc được text ⇒ BA không đọc được nội dung),
                // tránh cảm giác "đã tải lên mà BA không thấy gì".
                if (result.ScannedPdfNames.Count > 0)
                    TempData["SourceScanWarning"] =
                        Loc.T("RequirementsController.UploadSource.2", string.Join(", ", result.ScannedPdfNames));

                // BA đọc các nguồn mới, tóm tắt và xin xác nhận (thêm một lượt assistant) — đóng vòng phản
                // hồi ngay tại đầu vào. Kèm theo ghi chú người dùng gõ cạnh ảnh (nếu có) để BA đọc ảnh đúng
                // trọng tâm, và danh sách file vừa upload để lượt user hiển thị ảnh ngay trong hội thoại.
                // Fail-open: bước tóm tắt lỗi thì upload vẫn thành công (lỗi hiện thành lượt ⚠️ trong chat).
                var attachments = result.IngestedFiles
                    .Select(f => new ChatAttachment(f.Id, f.FileName,
                        f.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)))
                    .ToList();
                await _acknowledgeSourcesUseCase.ExecuteAsync(projectId, note, attachments);
            }
        }
        catch (SourceFileValidationException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToAction(nameof(Index), new { projectId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequirePermission(AppPermission.RequirementsManage)]
    // Kiểm tra theo id tài liệu nguồn (nguồn sự thật) — projectId trong form chỉ dùng để redirect.
    [RequireProjectAccess("id", ProjectResource.SourceFile, Denial = ProjectAccessDenial.RedirectToProjects)]
    public async Task<IActionResult> DeleteSource(Guid id, Guid projectId)
    {
        await _deleteProjectSourceUseCase.ExecuteAsync(id);
        return RedirectToAction(nameof(Index), new { projectId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequirePermission(AppPermission.RequirementsManage)]
    [RequireProjectAccess(Denial = ProjectAccessDenial.RedirectToProjects)]
    public async Task<IActionResult> WriteRequirement(Guid projectId)
    {
        // coalesce: lượt bấm nút KHÔNG mang thông tin mới nào, nên nếu vòng soạn trước còn đang chạy thì
        // gộp về chính nó thay vì xếp thêm một run sinh lại cùng bản draft (xem StartRequirementDraftWorkflowAsync).
        await _generateRequirementDraftUseCase.ExecuteAsync(projectId, coalesceWithActiveRun: true);
        TempData["WorkflowStarted"] = true;
        return RedirectToAction(nameof(Index), new { projectId });
    }

    // KHÔNG còn endpoint "ReopenCoverage" (nút "chưa đúng?" cạnh mỗi nhóm của panel Tiến độ khai thác đã
    // gỡ): panel là bảng thuật ngữ NỘI BỘ của BA, người dùng nghiệp vụ không đọc được "Vòng đời & trạng
    // thái" để biết mình có bấm đúng nhóm hay không. Đính chính nay đi qua chat như mọi điều khác — lượt
    // chắt lọc bản đồ hạ đúng nhóm xuống [MỘT PHẦN] kèm ghi chú AskedQuestionHistory.ReopenNote (miễn
    // phanh chống-hỏi-lại cho nhóm đó), và cổng Write Requirement đóng theo ở lượt kế tiếp.

    // SỬA BẢNG CỘT của file bảng tính: BA đã chốt và lưu bảng ở lượt đọc file, người dùng mở "Xem / sửa
    // bảng cột" trong bong bóng của lượt đó để tích lại / sửa nghĩa. Endpoint này CHỈ lưu — không có tin
    // nhắn nào gửi tiếp vào hội thoại (xem ConfirmSourceColumnMapUseCase).
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequirePermission(AppPermission.RequirementsManage)]
    [RequireProjectAccess(Denial = ProjectAccessDenial.JsonError)]
    public async Task<IActionResult> ConfirmColumnMap(Guid projectId, [FromForm] string mapJson)
    {
        var result = await _confirmSourceColumnMapUseCase.ExecuteAsync(projectId, mapJson, HttpContext.RequestAborted);
        return result.Files > 0
            ? Json(new { ok = true, files = result.Files })
            : Json(new { ok = false, error = Loc.T("RequirementsController.ConfirmColumnMap") });
    }

    // BẢNG PHÂN QUYỀN — BA tự soạn ở bước "Write Requirement" (PermissionMatrixDraftService), người dùng xem/sửa
    // ở popup mở từ nút «Xem bảng phân quyền» dưới panel Tiến độ khai thác. Popup đọc bảng tươi mỗi lần
    // mở (GET), rồi lưu bằng POST — CHỈ lưu, không có tin nhắn nào gửi tiếp vào khung chat.
    // Cả hai endpoint đòi THÊM RequirementsPermissionMatrix (xếp chồng = AND): ẩn nút ở View chỉ là bề mặt,
    // gọi thẳng URL vẫn phải bị chặn.
    [HttpGet]
    [RequirePermission(AppPermission.RequirementsManage)]
    [RequirePermission(AppPermission.RequirementsPermissionMatrix)]
    [RequireProjectAccess(Denial = ProjectAccessDenial.JsonError)]
    public async Task<IActionResult> PermissionMatrix(Guid projectId)
    {
        var result = await _getPermissionMatrixQuery.ExecuteAsync(projectId, HttpContext.RequestAborted);
        return Json(new { ok = result.Rows.Count > 0, rows = result.Rows, roles = result.Roles });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequirePermission(AppPermission.RequirementsManage)]
    [RequirePermission(AppPermission.RequirementsPermissionMatrix)]
    [RequireProjectAccess(Denial = ProjectAccessDenial.JsonError)]
    public async Task<IActionResult> ConfirmPermissionMatrix(
        Guid projectId, [FromForm] string matrixJson, [FromForm] string? rolesJson = null)
    {
        var result = await _confirmPermissionMatrixUseCase.ExecuteAsync(
            projectId, matrixJson, rolesJson, HttpContext.RequestAborted);
        return result.Rows > 0
            ? Json(new { ok = true, rows = result.Rows })
            : Json(new
            {
                ok = false,
                error = string.IsNullOrEmpty(result.Error)
                    ? Loc.T("RequirementsController.ConfirmPermissionMatrix")
                    : result.Error
            });
    }

    // BẢNG DỮ LIỆU — các trường của từng đối tượng nghiệp vụ, do lượt mô hình dữ liệu soạn ở bước "Write
    // Requirement" (UxDataModelService). Người dùng xem/sửa ở popup mở từ nút «Xem bảng dữ liệu» dưới panel Tiến
    // độ khai thác — cùng khuôn với bảng phân quyền: GET đọc tươi, POST CHỈ lưu.
    [HttpGet]
    [RequirePermission(AppPermission.RequirementsManage)]
    [RequireProjectAccess(Denial = ProjectAccessDenial.JsonError)]
    public async Task<IActionResult> DataModel(Guid projectId)
    {
        var result = await _getDataModelQuery.ExecuteAsync(projectId, HttpContext.RequestAborted);
        return Json(new { ok = result.Objects.Count > 0, objects = result.Objects, types = result.Types, maxFields = result.MaxFields });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequirePermission(AppPermission.RequirementsManage)]
    [RequireProjectAccess(Denial = ProjectAccessDenial.JsonError)]
    public async Task<IActionResult> ConfirmDataModel(Guid projectId, [FromForm] string modelJson)
    {
        var result = await _confirmDataModelUseCase.ExecuteAsync(projectId, modelJson, HttpContext.RequestAborted);
        return result.Fields > 0
            ? Json(new { ok = true, fields = result.Fields, notice = result.Notice })
            : Json(new
            {
                ok = false,
                error = string.IsNullOrEmpty(result.Error) ? Loc.T("RequirementsController.ConfirmDataModel") : result.Error
            });
    }

    // DUYỆT DANH SÁCH MÀN trước khi dựng POC: đổi dạng một màn ngay trên thẻ màn ở tab "Trực quan" của bản Brief
    // nháp (ChangeScreenPatternUseCase). CHỈ lưu, như bảng dữ liệu — nhưng cùng phạm vi khoá với ghi chú Brief:
    // nó sửa đúng thứ bản đang chờ duyệt sẽ dựng.
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequirePermission(AppPermission.RequirementsManage)]
    [RequireProjectAccess(Denial = ProjectAccessDenial.JsonError)]
    public async Task<IActionResult> ChangeScreenPattern(Guid projectId, [FromForm] Guid documentId, [FromForm] string screenId, [FromForm] string pattern)
    {
        if (!await IsChatOwnerAsync(projectId))
            return Json(new { ok = false, error = ChatOwnerOnlyMessage });

        if (await _pocAcceptanceGate.IsLockedAsync(projectId, HttpContext.RequestAborted))
            return Json(new { ok = false, error = PocAcceptanceGate.LockedMessage });

        var result = await _changeScreenPatternUseCase.ExecuteAsync(projectId, documentId, screenId, pattern, HttpContext.RequestAborted);
        return result.Pattern.Length > 0
            ? Json(new { ok = true, pattern = result.Pattern })
            : Json(new
            {
                ok = false,
                error = string.IsNullOrEmpty(result.Error) ? Loc.T("RequirementsController.ChangeScreenPattern") : result.Error
            });
    }

    // Ghi chú người dùng ghim trực tiếp lên bản xem trước Product Brief → gom thành một lượt phản hồi
    // trong hội thoại rồi chạy lại workflow soạn Brief (tái dùng đúng vòng "Write Requirement").
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequirePermission(AppPermission.RequirementsManage)]
    [RequireProjectAccess(Denial = ProjectAccessDenial.JsonError)]
    public async Task<IActionResult> ReviseBrief(Guid projectId, [FromForm] string notesJson)
    {
        // Ghi chú trên bản xem trước Brief đi vào ĐÚNG transcript mà khung chat ghi (một lượt user rồi
        // chạy lại vòng soạn draft), nên nó nằm trong cùng phạm vi khoá — bỏ sót là để hở một cửa ghi
        // ngay cạnh cửa vừa khoá.
        if (!await IsChatOwnerAsync(projectId))
            return Json(new { ok = false, error = ChatOwnerOnlyMessage });

        if (await _pocAcceptanceGate.IsLockedAsync(projectId, HttpContext.RequestAborted))
            return Json(new { ok = false, error = PocAcceptanceGate.LockedMessage });

        List<BriefNote> notes;
        try
        {
            notes = JsonSerializer.Deserialize<List<BriefNote>>(notesJson ?? "[]",
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new List<BriefNote>();
        }
        catch
        {
            return Json(new { ok = false, error = Loc.T("RequirementsController.ReviseBrief") });
        }

        var result = await _reviseBriefFromNotesUseCase.ExecuteAsync(projectId, notes, User.Identity?.Name);
        return result switch
        {
            ReviseBriefResult.Ok => Json(new { ok = true }),
            ReviseBriefResult.NoNotes => Json(new { ok = false, error = Loc.T("RequirementsController.ReviseBrief.2") }),
            ReviseBriefResult.BaNotConfigured => Json(new { ok = false, error = Loc.T("RequirementsController.ReviseBrief.3") }),
            _ => Json(new { ok = false, error = RequirementScreenText.NoteSendFailed })
        };
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequirePermission(AppPermission.RequirementsManage)]
    [RequireProjectAccess(Denial = ProjectAccessDenial.RedirectToProjects)]
    public async Task<IActionResult> Approve(Guid projectId)
    {
        var result = await _approveRequirementUseCase.ExecuteAsync(projectId);

        if (result == ApproveRequirementResult.ProjectNotFound)
            return RedirectToAction("Index", "Projects");

        if (result == ApproveRequirementResult.MissingProductBrief)
        {
            TempData["Error"] = Loc.T("RequirementsController.Approve");
            return RedirectToAction(nameof(Index), new { projectId });
        }

        if (result == ApproveRequirementResult.NoDraftDocuments)
            return RedirectToAction(nameof(Index), new { projectId });

        if (result == ApproveRequirementResult.PromotionFailed)
        {
            TempData["Error"] = Loc.T("RequirementsController.Approve.2");
            return RedirectToAction(nameof(Index), new { projectId });
        }

        if (result == ApproveRequirementResult.WorkflowStartFailed)
        {
            TempData["Error"] = Loc.T("RequirementsController.Approve.3");
            return RedirectToAction(nameof(Index), new { projectId });
        }

        TempData["WorkflowStarted"] = true;
        return RedirectToAction(nameof(Index), new { projectId });
    }

    // Cổng DUYỆT/ĐẨY bước delivery (ApproveStage/RejectStage/RequestRevision) sống ở
    // AgentDashboardController và yêu cầu quyền DeliveryAdvance: user thường dừng ở bước POC,
    // chỉ TeamDev/Admin mới đẩy tiếp các bước Architecture/code/test trên Agent Dashboard.

    // CHẠY LẠI bước đã thất bại thì khác — lỗi thường là tạm thời (LLM rớt kết nối) và điển hình rơi
    // vào chính workflow "Write Requirement" do user thường tự chạy. Vì họ KHÔNG có quyền vào Agent
    // Dashboard, ta cho retry ngay tại trang Requirements với quyền RequirementsManage (bằng đúng quyền
    // để bấm "Write Requirement"/"Approve"). Chỉ re-queue đúng task đã hỏng — không duyệt, không đẩy bước
    // kế — nên không đụng ranh giới quyền DeliveryAdvance. Trả JSON để banner (render bằng JS) tự xử lý.
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequirePermission(AppPermission.RequirementsManage)]
    [RequireProjectAccess(Denial = ProjectAccessDenial.JsonError)]
    public async Task<IActionResult> RetryWorkflow(Guid projectId, Guid? runId = null, bool restart = false)
    {
        var result = await _retryWorkflowUseCase.ExecuteAsync(projectId, runId, restart);

        return result == RetryWorkflowResult.Requeued
            ? Json(new { ok = true })
            : Json(new { ok = false, error = Loc.T("RequirementsController.RetryWorkflow") });
    }

    [HttpGet]
    [RequireProjectAccess]
    public async Task<IActionResult> WorkflowStatus(Guid projectId, Guid? runId = null, long afterSeq = 0)
    {
        return Json(await _getWorkflowStatusQuery.ExecuteAsync(projectId, runId, afterSeq));
    }

    // Server-Sent Events: đẩy realtime tiến độ + token "suy nghĩ" của agent cho một run, thay vì để
    // trình duyệt poll mỗi 1.5s. Trả về Task (ghi thẳng vào Response body) đúng giao thức text/event-stream.
    [HttpGet]
    // Chặn trước khi mở stream: EventSource nhận lỗi HTTP và client tự rơi về polling (vốn cũng chặn).
    [RequireProjectAccess]
    public async Task WorkflowStream(Guid projectId, Guid runId, long afterSeq = 0)
    {
        Response.StatusCode = 200;
        Response.ContentType = "text/event-stream";
        Response.Headers.CacheControl = "no-cache";
        // Không set header "Connection" tay: nó là reserved header, set sẽ ném lỗi dưới HTTP/2 (mặc định của Kestrel khi HTTPS).
        // Tắt buffering (cả của Kestrel lẫn reverse-proxy như nginx) để mỗi frame tới ngay browser.
        Response.Headers["X-Accel-Buffering"] = "no";
        HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        var cancellationToken = HttpContext.RequestAborted;

        try
        {
            await foreach (var ev in _streamWorkflowProgressQuery.ExecuteAsync(projectId, runId, afterSeq, cancellationToken))
            {
                var frame = ev is null
                    ? ": ping\n\n"
                    : $"data: {JsonSerializer.Serialize(ev, SseJsonOptions)}\n\n";

                await Response.WriteAsync(frame, cancellationToken);
                await Response.Body.FlushAsync(cancellationToken);
            }

            // Báo client đóng kết nối thay vì để EventSource tự reconnect (run đã kết thúc, không còn gì để stream).
            await Response.WriteAsync("event: end\ndata: {}\n\n", cancellationToken);
            await Response.Body.FlushAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Client đã rời trang (RequestAborted): kết thúc êm, không phải lỗi.
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequirePermission(AppPermission.RequirementsManage)]
    [RequireProjectAccess(Denial = ProjectAccessDenial.RedirectToProjects)]
    public async Task<IActionResult> NewChat(Guid projectId)
    {
        // Mở hội thoại mới cũng là GHI vào hội thoại — khoá sau nghiệm thu chặn luôn, nếu không thì
        // "chat bị khoá" chỉ đúng với ô nhập còn nút này vẫn xoá sạch được ngữ cảnh đang khoá.
        if (!await IsChatOwnerAsync(projectId))
        {
            TempData["Error"] = ChatOwnerOnlyMessage;
            return RedirectToAction(nameof(Index), new { projectId });
        }

        if (await _pocAcceptanceGate.IsLockedAsync(projectId, HttpContext.RequestAborted))
        {
            TempData["Error"] = PocAcceptanceGate.LockedMessage;
            return RedirectToAction(nameof(Index), new { projectId });
        }

        await _startNewChatUseCase.ExecuteAsync(projectId);
        return RedirectToAction(nameof(Index), new { projectId });
    }

    // Lịch sử revision của một tài liệu sinh ra (metadata) — cho modal "Lịch sử" ở trang Requirements
    // và Agent Dashboard (dashboard gọi chéo sang đây; TeamDev/Admin đều có RequirementsView).
    [HttpGet]
    [RequireProjectAccess("id", ProjectResource.Document, Message = "Document not found.")]
    public async Task<IActionResult> DocumentRevisions(Guid id)
    {
        var result = await _getDocumentRevisionsQuery.ExecuteAsync(id, HttpContext.RequestAborted);
        if (result == null)
            return NotFound("Document not found.");

        return Json(result);
    }

    // Diff một revision so với revision liền trước của cùng tài liệu (tính lúc xem).
    [HttpGet]
    [RequireProjectAccess("id", ProjectResource.DocumentRevision, Message = "Revision not found.")]
    public async Task<IActionResult> DocumentRevisionDiff(Guid id)
    {
        var result = await _getDocumentRevisionDiffQuery.ExecuteAsync(id, HttpContext.RequestAborted);
        if (result == null)
            return NotFound("Revision not found.");

        return Json(result);
    }

    [HttpGet]
    [RequireProjectAccess("id", ProjectResource.Document, Message = "Document not found.")]
    public async Task<IActionResult> DocumentPreview(Guid id)
    {
        var result = await _getDocumentPreviewQuery.ExecuteAsync(id);
        if (result == null)
            return NotFound("Document not found.");

        return Json(result);
    }

    // Tab "Trực quan" của popup Product Brief: thẻ màn hình + timeline luồng, dựng từ ảnh chụp bản thiết kế UX và
    // bảng luồng lưu kèm bản Brief đó (GetBriefVisualQuery). 204 = bản Brief không có ảnh chụp (soạn trước khi có
    // tab này) — requirements.js khi đó chỉ để tab Văn bản.
    [HttpGet]
    [RequireProjectAccess("id", ProjectResource.Document, Message = "Document not found.")]
    public async Task<IActionResult> BriefVisual(Guid id)
    {
        var vm = await _getBriefVisualQuery.ExecuteAsync(id, HttpContext.RequestAborted);
        if (vm == null)
            return NoContent();

        return PartialView("_BriefVisual", vm);
    }

    [HttpGet]
    [RequireProjectAccess("id", ProjectResource.Document, Message = "Document not found.")]
    public async Task<IActionResult> DownloadDocument(Guid id)
    {
        var result = await _getDocumentDownloadQuery.ExecuteAsync(id);
        if (result == null)
            return NotFound("Document not found.");

        return PhysicalFile(result.FilePath, result.ContentType, result.FileName);
    }

    // Nội dung một tài liệu nguồn (ProjectSourceFile) — bubble hội thoại dùng làm src cho ảnh đính kèm.
    // Trả inline (không ép download); 404 khi nguồn đã bị xóa để bubble ẩn ảnh hỏng.
    [HttpGet]
    [RequireProjectAccess("id", ProjectResource.SourceFile, Message = "Source not found.")]
    public async Task<IActionResult> SourceContent(Guid id)
    {
        var result = await _getSourceFileContentQuery.ExecuteAsync(id, HttpContext.RequestAborted);
        if (result == null)
            return NotFound("Source not found.");

        // Trang HTML người dùng upload (mockup) mở "bản gốc" ngay trên origin của app: không sandbox thì script
        // trong file chạy với phiên đăng nhập của người xem — stored XSS. Cùng rào với POC demo.
        if (result.ContentType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase))
            Response.Headers["Content-Security-Policy"] = PocDemoResponse.SandboxCsp;

        return PhysicalFile(result.FilePath, result.ContentType);
    }
}
