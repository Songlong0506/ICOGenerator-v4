using ICOGenerator.Localization;
using ICOGenerator.Application.Projects;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Security;
using Microsoft.AspNetCore.Mvc;
using ICOGenerator.Application.AgentDashboard;
using ICOGenerator.Application.Documents;
using ICOGenerator.Application.Workflows;
using ICOGenerator.Web.Filters;

namespace ICOGenerator.Controllers;

// Dashboard agent theo dự án (chỉ đọc) — đi vào từ màn hình Projects nên gắn cùng quyền xem Agents.
// Cổng duyệt/đẩy các bước delivery sống ở đây (xem các action POST bên dưới) và yêu cầu thêm
// quyền DeliveryAdvance: user thường dừng ở POC, chỉ TeamDev/Admin mới đẩy tiếp Architecture/code/test.
[RequirePermission(AppPermission.AgentsView)]
public class AgentDashboardController : Controller
{
    private readonly GetAgentDashboardQuery _getAgentDashboardQuery;
    private readonly GetAgentStatsQuery _getAgentStatsQuery;
    private readonly GetWorkflowStatusQuery _getWorkflowStatusQuery;
    private readonly GetActiveAgentsQuery _getActiveAgentsQuery;
    private readonly GetAgentActivityQuery _getAgentActivityQuery;
    private readonly GetAgentCallLogsQuery _getAgentCallLogsQuery;
    private readonly GetCallLogDetailQuery _getCallLogDetailQuery;
    private readonly GetCallLogImageQuery _getCallLogImageQuery;
    private readonly ExportCallLogQuery _exportCallLogQuery;
    private readonly ExportCallLogTurnQuery _exportCallLogTurnQuery;
    private readonly GetDocumentPreviewQuery _getDocumentPreviewQuery;
    private readonly ApproveStageUseCase _approveStageUseCase;
    private readonly RejectStageUseCase _rejectStageUseCase;
    private readonly RequestStageRevisionUseCase _requestStageRevisionUseCase;
    private readonly RetryWorkflowUseCase _retryWorkflowUseCase;
    private readonly UpdateDeliveryConfigUseCase _updateDeliveryConfigUseCase;
    private readonly IProjectAccessGuard _projectAccess;

    public AgentDashboardController(
        GetAgentDashboardQuery getAgentDashboardQuery,
        GetAgentStatsQuery getAgentStatsQuery,
        GetWorkflowStatusQuery getWorkflowStatusQuery,
        GetActiveAgentsQuery getActiveAgentsQuery,
        GetAgentActivityQuery getAgentActivityQuery,
        GetAgentCallLogsQuery getAgentCallLogsQuery,
        GetCallLogDetailQuery getCallLogDetailQuery,
        GetCallLogImageQuery getCallLogImageQuery,
        ExportCallLogQuery exportCallLogQuery,
        ExportCallLogTurnQuery exportCallLogTurnQuery,
        GetDocumentPreviewQuery getDocumentPreviewQuery,
        ApproveStageUseCase approveStageUseCase,
        RejectStageUseCase rejectStageUseCase,
        RequestStageRevisionUseCase requestStageRevisionUseCase,
        RetryWorkflowUseCase retryWorkflowUseCase,
        UpdateDeliveryConfigUseCase updateDeliveryConfigUseCase,
        IProjectAccessGuard projectAccess)
    {
        _getAgentDashboardQuery = getAgentDashboardQuery;
        _getAgentStatsQuery = getAgentStatsQuery;
        _getWorkflowStatusQuery = getWorkflowStatusQuery;
        _getActiveAgentsQuery = getActiveAgentsQuery;
        _getAgentActivityQuery = getAgentActivityQuery;
        _getAgentCallLogsQuery = getAgentCallLogsQuery;
        _getCallLogDetailQuery = getCallLogDetailQuery;
        _getCallLogImageQuery = getCallLogImageQuery;
        _exportCallLogQuery = exportCallLogQuery;
        _exportCallLogTurnQuery = exportCallLogTurnQuery;
        _getDocumentPreviewQuery = getDocumentPreviewQuery;
        _approveStageUseCase = approveStageUseCase;
        _rejectStageUseCase = rejectStageUseCase;
        _requestStageRevisionUseCase = requestStageRevisionUseCase;
        _retryWorkflowUseCase = retryWorkflowUseCase;
        _updateDeliveryConfigUseCase = updateDeliveryConfigUseCase;
        _projectAccess = projectAccess;
    }

    // TeamDev/Admin có ProjectsViewAll nên luôn pass; [RequireProjectAccess] chỉ chặn role tùy biến có
    // AgentsView nhưng KHÔNG có ProjectsViewAll khỏi dòm dashboard của project người khác qua GUID.
    // Chỉ DocumentPreview còn tự kiểm tra trong thân action (hai cách định địa chỉ, xem tại chỗ).
    private Task<bool> CanAccessProjectAsync(Guid projectId) =>
        _projectAccess.CanAccessProjectAsync(User, projectId, HttpContext.RequestAborted);

    [RequireProjectAccess(Denial = ProjectAccessDenial.RedirectToProjects)]
    public async Task<IActionResult> Index(Guid projectId)
    {
        var result = await _getAgentDashboardQuery.ExecuteAsync(projectId);
        if (result == null)
            return RedirectToAction("Index", "Projects");

        ViewBag.Agents = result.Agents;
        ViewBag.Phases = result.Phases;
        ViewBag.WorkspaceDocuments = result.WorkspaceDocuments;
        ViewBag.AgentStats = result.Stats;
        return View(result.Project);
    }

    [HttpGet]
    [RequireProjectAccess]
    public async Task<IActionResult> WorkflowStatus(Guid projectId)
    {
        // Poll 2,5 giây của dashboard không đọc events (feed sự kiện có poll riêng ở AgentActivity) ⇒ bỏ
        // backlog tới 300 sự kiện/run khỏi mỗi lượt poll, giống requirement-workflow.js đã làm với afterSeq.
        return Json(await _getWorkflowStatusQuery.ExecuteAsync(projectId, afterSeq: long.MaxValue));
    }

    // Lightweight poll for the dashboard: which agents currently have work in flight.
    [HttpGet]
    [RequireProjectAccess]
    public async Task<IActionResult> ActiveAgents(Guid projectId)
    {
        return Json(await _getActiveAgentsQuery.ExecuteAsync(projectId));
    }

    // Lightweight poll for the dashboard table: per-agent Share / Total Tokens / Calls / Last Activity.
    // Keeps those columns live while agents run, without reloading the page.
    [HttpGet]
    [RequireProjectAccess]
    public async Task<IActionResult> AgentStats(Guid projectId)
    {
        return Json(await _getAgentStatsQuery.ExecuteAsync(projectId));
    }

    // Live operation feed for one agent's running task — backs the debug popup.
    [HttpGet]
    [RequireProjectAccess]
    public async Task<IActionResult> AgentActivity(Guid projectId, Guid agentId, long afterSeq = 0)
    {
        return Json(await _getAgentActivityQuery.ExecuteAsync(projectId, agentId, afterSeq));
    }

    [HttpGet]
    [RequireProjectAccess]
    public async Task<IActionResult> AgentCallLogs(
        Guid projectId, Guid agentId, int page = 1, int pageSize = 10,
        string? purpose = null, string? status = null,
        DateTime? fromUtc = null, DateTime? toUtc = null,
        string? sort = null, string? dir = null)
    {
        // "Elements per page" chỉ nhận các giá trị chuẩn; ngoài danh sách thì về mặc định.
        if (pageSize is not (10 or 50 or 100)) pageSize = 10;

        return Json(await _getAgentCallLogsQuery.ExecuteAsync(
            projectId, agentId, page, pageSize,
            purpose, status, fromUtc, toUtc, sort, dir));
    }

    [HttpGet]
    [RequireProjectAccess("id", ProjectResource.CallLog)]
    public async Task<IActionResult> CallLogDetail(Guid id)
    {
        var result = await _getCallLogDetailQuery.ExecuteAsync(id);
        return result == null ? NotFound() : Json(result);
    }

    // Một tấm ảnh đã gửi kèm lời gọi model (RequestJson chỉ mô tả ảnh, bytes nằm trên đĩa — xem
    // ModelCallImageStore). Cùng cổng quyền với CallLogDetail: xem được chi tiết lời gọi thì xem được ảnh
    // của chính lời gọi đó. 'index' là số thứ tự trong RequestJson; đường dẫn thật do server tự dựng.
    [HttpGet]
    [RequireProjectAccess("id", ProjectResource.CallLog)]
    public async Task<IActionResult> CallLogImage(Guid id, int index)
    {
        var image = await _getCallLogImageQuery.ExecuteAsync(id, index, HttpContext.RequestAborted);
        // Không có file: log cũ (trước khi có tính năng), tính năng bị tắt, hoặc workspace đã bị xóa. UI
        // hiện ô "ảnh không còn" thay vì vỡ layout.
        return image == null ? NotFound() : PhysicalFile(image.Path, image.ContentType);
    }

    // Tải MỘT lời gọi ra file Markdown (request đầy đủ + response) để mang đi hỏi chỗ khác. Cùng cổng quyền
    // với CallLogDetail vì nội dung là một: khác nhau ở chỗ bản tải về ra khỏi app, nên không được có đường
    // vào nào rộng hơn màn xem.
    [HttpGet]
    [RequireProjectAccess("id", ProjectResource.CallLog)]
    public async Task<IActionResult> CallLogExport(Guid id)
    {
        var file = await _exportCallLogQuery.ExecuteAsync(id, HttpContext.RequestAborted);
        return file == null ? NotFound() : Markdown(file);
    }

    // Tải CẢ CỤM lời gọi quanh một lời gọi: một thao tác người dùng tốn vài lượt gọi model nối nhau, và lỗi
    // của lượt này thường sinh ra từ lượt kia (xem ExportCallLogTurnQuery về cách ranh giới cụm được suy ra).
    [HttpGet]
    [RequireProjectAccess("id", ProjectResource.CallLog)]
    public async Task<IActionResult> CallLogTurnExport(Guid id)
    {
        var file = await _exportCallLogTurnQuery.ExecuteAsync(id, HttpContext.RequestAborted);
        return file == null ? NotFound() : Markdown(file);
    }

    // charset=utf-8 tường minh: bản xuất là tiếng Việt có dấu, thiếu nó thì trình duyệt/editor đoán bảng mã
    // và file mở ra thành ký tự rác.
    private FileContentResult Markdown(CallLogExportFile file) =>
        File(System.Text.Encoding.UTF8.GetBytes(file.Markdown), "text/markdown; charset=utf-8", file.FileName);

    [HttpGet]
    public async Task<IActionResult> DocumentPreview(Guid id, Guid projectId, string? path)
    {
        // Hai cách định địa chỉ (xem GetDocumentPreviewQuery): theo projectId + path (file chỉ nằm trên
        // đĩa) thì kiểm tra project; theo id dòng ProjectDocument thì giải ngược document → project.
        var allowed = !string.IsNullOrWhiteSpace(path)
            ? await CanAccessProjectAsync(projectId)
            : await _projectAccess.CanAccessDocumentAsync(User, id, HttpContext.RequestAborted);
        if (!allowed)
            return NotFound();

        var result = await _getDocumentPreviewQuery.ExecuteAsync(id, projectId, path);
        return result == null ? NotFound() : Json(result);
    }

    // Trước đây các action này nằm ở RequirementsController; đã chuyển về đây để gom cổng duyệt cùng
    // chỗ artifact được duyệt (workspace 5 phase) và để redirect quay lại đúng dashboard.

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequirePermission(AppPermission.DeliveryAdvance)]
    [RequireProjectAccess(Denial = ProjectAccessDenial.RedirectToProjects)]
    public async Task<IActionResult> ApproveStage(Guid projectId, Guid? runId = null)
    {
        var result = await _approveStageUseCase.ExecuteAsync(projectId, runId);

        TempData["Error"] = result switch
        {
            ApproveStageResult.MissingAgent => Loc.T("AgentDashboardController.ApproveStage"),
            ApproveStageResult.MissingGitUrls => Loc.T("AgentDashboardController.ApproveStage.2"),
            ApproveStageResult.MissingBoschTemplate => Loc.T("AgentDashboardController.ApproveStage.3"),
            _ => null
        };

        return RedirectToAction(nameof(Index), new { projectId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequirePermission(AppPermission.DeliveryAdvance)]
    [RequireProjectAccess(Denial = ProjectAccessDenial.RedirectToProjects)]
    public async Task<IActionResult> RejectStage(Guid projectId, Guid? runId = null)
    {
        var result = await _rejectStageUseCase.ExecuteAsync(projectId, runId);

        if (result == RejectStageResult.PocGateNotRejectable)
            TempData["Error"] = Loc.T("AgentDashboardController.RejectStage");

        return RedirectToAction(nameof(Index), new { projectId });
    }

    // Lựa chọn thứ ba tại cổng duyệt: gửi nhận xét để agent SỬA LẠI bước hiện tại thay vì hủy cả
    // workflow (Reject) rồi chạy lại từ đầu. KHÔNG dùng được ở cổng POC: ở đó mọi yêu cầu sửa đi qua trang
    // POC Review (ghim ghi chú → Send note, có bước phân loại) — use case trả PocGateUsesPocReview.
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequirePermission(AppPermission.DeliveryAdvance)]
    [RequireProjectAccess(Denial = ProjectAccessDenial.RedirectToProjects)]
    public async Task<IActionResult> RequestRevision(Guid projectId, string? feedback, Guid? runId = null)
    {
        var result = await _requestStageRevisionUseCase.ExecuteAsync(projectId, feedback, runId);

        TempData["Error"] = result switch
        {
            RequestStageRevisionResult.MissingFeedback => Loc.T("AgentDashboardController.RequestRevision"),
            RequestStageRevisionResult.RevisionLimitReached => Loc.T("AgentDashboardController.RequestRevision.2"),
            RequestStageRevisionResult.NoWaitingRun => Loc.T("AgentDashboardController.RequestRevision.3"),
            RequestStageRevisionResult.PocGateUsesPocReview => Loc.T("AgentDashboardController.RequestRevision.5"),
            _ => null
        };

        if (result == RequestStageRevisionResult.Queued)
            TempData["Info"] = Loc.T("AgentDashboardController.RequestRevision.4");

        return RedirectToAction(nameof(Index), new { projectId });
    }

    // Chạy lại bước đã thất bại (vd POC) mà không Approve lại từ đầu — dùng khi lỗi tạm thời như
    // LLM rớt kết nối. Re-queue đúng task đã hỏng, worker sẽ tiếp tục từ chỗ đó (tới từng bước agent, nhờ
    // checkpoint); restart = true thì bỏ checkpoint và chạy lại cả bước.
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequirePermission(AppPermission.DeliveryAdvance)]
    [RequireProjectAccess(Denial = ProjectAccessDenial.RedirectToProjects)]
    public async Task<IActionResult> RetryWorkflow(Guid projectId, Guid? runId = null, bool restart = false)
    {
        var result = await _retryWorkflowUseCase.ExecuteAsync(projectId, runId, restart);

        if (result == RetryWorkflowResult.NoFailedRun || result == RetryWorkflowResult.NoRetryableTask)
            TempData["Error"] = Loc.T("AgentDashboardController.RetryWorkflow");

        return RedirectToAction(nameof(Index), new { projectId });
    }

    // Team kỹ thuật điền cấu hình delivery (Generation Mode, Backend/Frontend Git, nhánh đích, tài khoản Git) mà end-user không cần
    // biết lúc tạo project. Cùng quyền DeliveryAdvance với các cổng duyệt vì cùng một nhóm người dùng.
    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequirePermission(AppPermission.DeliveryAdvance)]
    [RequireProjectAccess("vm.ProjectId", Denial = ProjectAccessDenial.RedirectToProjects)]
    public async Task<IActionResult> UpdateDeliveryConfig(UpdateDeliveryConfigVm vm)
    {
        var result = await _updateDeliveryConfigUseCase.ExecuteAsync(vm);

        if (result == UpdateDeliveryConfigResult.ProjectNotFound)
            TempData["Error"] = Loc.T("AgentDashboardController.UpdateDeliveryConfig");
        else if (result == UpdateDeliveryConfigResult.InvalidBaseBranch)
            TempData["Error"] = Loc.T("AgentDashboardController.UpdateDeliveryConfig.3");
        else
            TempData["Info"] = Loc.T("AgentDashboardController.UpdateDeliveryConfig.2");

        return RedirectToAction(nameof(Index), new { projectId = vm.ProjectId });
    }
}
