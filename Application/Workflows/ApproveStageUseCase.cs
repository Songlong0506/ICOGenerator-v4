using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Poc.Handoff;
using ICOGenerator.Services.Repositories;
using ICOGenerator.Services.Workflows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace ICOGenerator.Application.Workflows;

public enum ApproveStageResult
{
    Advanced,             // đã enqueue bước kế
    Completed,            // không còn bước kế → workflow hoàn tất
    NoPendingStage,       // không có workflow nào đang chờ duyệt
    MissingAgent,         // không tìm thấy agent cho vai của bước kế
    MissingGitUrls,       // bước kế (Pull Request) cần Git URL cho MỌI repo đích nhưng còn thiếu
    MissingBoschTemplate  // khung Bosch được chọn nhưng chưa cấu hình URL repo template
}

/// <summary>
/// Cổng duyệt: khi một bước delivery đã chạy xong và workflow đang ở
/// <see cref="WorkflowRunStatus.WaitingForHuman"/>, người dùng bấm duyệt để mở bước kế.
/// Đây là chỗ enqueue task cho bước tiếp theo (worker chỉ chạy, không tự nhảy bước).
/// </summary>
public class ApproveStageUseCase
{
    private readonly AppDbContext _db;
    private readonly IProjectArtifactCatalog _artifactCatalog;
    private readonly PocHandoffService? _handoff;
    private readonly BoschTemplateSeeder? _boschTemplate;
    private readonly ILogger<ApproveStageUseCase> _logger;

    // handoff/logger tuỳ chọn: test dựng use case không cần workspace; DI luôn truyền đủ.
    public ApproveStageUseCase(
        AppDbContext db,
        IProjectArtifactCatalog artifactCatalog,
        PocHandoffService? handoff = null,
        ILogger<ApproveStageUseCase>? logger = null,
        BoschTemplateSeeder? boschTemplate = null)
    {
        _db = db;
        _artifactCatalog = artifactCatalog;
        _handoff = handoff;
        _boschTemplate = boschTemplate;
        _logger = logger ?? NullLogger<ApproveStageUseCase>.Instance;
    }

    public async Task<ApproveStageResult> ExecuteAsync(Guid projectId, Guid? runId = null)
    {
        var run = await FindPendingRunAsync(projectId, runId);
        if (run == null)
            return ApproveStageResult.NoPendingStage;

        // HÀNG ĐỢI HỌC từ nhận xét ở cổng duyệt: bấm duyệt nghĩa là bước này ĐÃ ĐẠT, nên các nhận xét
        // người duyệt gõ trên đường tới đó là một tập bằng chứng đã đóng về chỗ vai này làm chưa đúng
        // ngay từ đầu. Phải nằm TRƯỚC nhánh "hết bước kế" bên dưới, nếu không nhận xét ở bước CUỐI
        // (Pull Request) không bao giờ được học. Chỉ bật cờ — cổng duyệt chạy đồng bộ trong request nên
        // không được gọi LLM; StageRevisionMemoryService chắt lọc nền trong task kế.
        await MarkStageRevisionHarvestPendingAsync(run);

        var next = DeliveryPipeline.Next(run.CurrentStage);
        if (next == null)
        {
            // Phòng thủ: không còn bước kế thì coi như hoàn tất.
            run.Status = WorkflowRunStatus.Completed;
            run.CurrentStage = WorkflowStageKey.Completed;
            run.FinishedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
            return ApproveStageResult.Completed;
        }

        // Cổng cấu hình delivery (do TeamDev điền ở Agent Dashboard): chặn đẩy sang đúng bước CẦN field
        // mà field còn trống — thay vì để worker âm thầm mặc định rồi sinh sai. Mỗi field gác đúng stage
        // đầu tiên tiêu thụ nó: Generation Mode ở Architecture/Implementation, Git URL ở Pull Request.
        var configError = await ValidateDeliveryConfigAsync(projectId, next.Stage);
        if (configError != null)
            return configError.Value;

        var agent = await _db.Agents.FirstOrDefaultAsync(a => a.RoleKey == next.Role);
        if (agent == null)
            return ApproveStageResult.MissingAgent;

        var input = await ResolveInputAsync(projectId, run, next.InputSource);

        // HÀNG ĐỢI HỌC từ bản demo: người dùng bấm duyệt ở đây nghĩa là bản demo đã đạt, và mọi ghi chú họ
        // ghim trên đường tới đó giờ là một tập bằng chứng ĐÃ ĐÓNG về những gì buổi phỏng vấn bỏ sót.
        // Trước đây rút ngay sau mỗi vòng chỉnh sửa: tốn một lời gọi LLM cho MỖI vòng và học từ bản vá chưa
        // ai xác nhận. Ở đây chỉ bật cờ (một UPDATE) — cổng duyệt chạy đồng bộ trong request nên không được
        // gọi LLM; RequirementMemoryHarvester chắt lọc nền trong task kế. Xem PocFeedbackMemoryService.
        var leavingPoc = run.CurrentStage == WorkflowStageKey.PocPreview;
        if (leavingPoc)
            await MarkPocFeedbackHarvestPendingAsync(projectId);

        _db.AgentTasks.Add(new AgentTask
        {
            WorkflowRunId = run.Id,
            ProjectId = projectId,
            AgentId = agent.Id,
            Type = next.TaskType,
            Status = AgentTaskStatus.Queued,
            Title = next.Title,
            Input = input
        });

        run.CurrentStage = next.Stage;
        run.Status = WorkflowRunStatus.Queued; // worker sẽ chuyển sang Running khi nhận task

        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            // WorkflowRun.Status là concurrency token: một request song song (double-click / hai người
            // duyệt) đã chuyển run khỏi WaitingForHuman trước — bên thua KHÔNG enqueue task trùng, coi
            // như không còn bước chờ duyệt. Task mới nằm cùng SaveChanges nên cũng không được ghi.
            return ApproveStageResult.NoPendingStage;
        }

        if (leavingPoc)
            await LockApprovedPocAsync(projectId);

        return ApproveStageResult.Advanced;
    }

    // Duyệt cổng POC = chốt bản demo: đóng băng đặc tả màn hình đang có làm bản ĐÃ DUYỆT và dựng gói bàn giao
    // (đặc tả UI, token, bản đồ component) mà bước Architecture/Implementation đọc. Chạy SAU khi lưu thành công
    // (bên thua tranh chấp không chốt gì) và không làm hỏng cổng duyệt: lỗi ghi workspace chỉ được log — bước kế
    // vẫn dựng lại gói từ bản hiện tại khi cần.
    private async Task LockApprovedPocAsync(Guid projectId)
    {
        if (_handoff == null)
            return;
        try
        {
            var name = await _db.Projects.Where(p => p.Id == projectId).Select(p => p.Name).FirstOrDefaultAsync();
            if (name != null)
                await _handoff.LockApprovedAsync(projectId, name);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not lock the approved POC hand-off for project {ProjectId}.", projectId);
        }
    }

    // Bật cờ hàng đợi học cho các task CHỈNH SỬA của bước vừa được duyệt. AgentTask không lưu stage, nên
    // lọc theo TaskType — trong DeliveryPipeline.Steps mỗi stage ứng đúng một TaskType nên phép lọc này
    // không lẫn sang bước khác của cùng run. Ghi lên entity đang track, đi cùng lần lưu của cổng duyệt.
    private async Task MarkStageRevisionHarvestPendingAsync(WorkflowRun run)
    {
        var step = DeliveryPipeline.Find(run.CurrentStage);
        if (step == null)
            return;

        var revised = await _db.AgentTasks
            .Where(t => t.WorkflowRunId == run.Id
                        && t.Type == step.TaskType
                        && t.RevisionFeedback != null
                        && !t.PendingLessonHarvest)
            .ToListAsync();

        foreach (var task in revised)
            task.PendingLessonHarvest = true;
    }

    // Bật cờ hàng đợi học từ ghi chú POC. Ghi lên entity đang track chứ không SaveChanges riêng: nó đi
    // cùng lần lưu của cổng duyệt bên dưới, nên một request thua concurrency (double-click) không để lại
    // cờ mồ côi cho một lần duyệt chưa từng xảy ra.
    private async Task MarkPocFeedbackHarvestPendingAsync(Guid projectId)
    {
        var project = await _db.Projects.FirstOrDefaultAsync(p => p.Id == projectId);
        if (project != null)
            project.PendingPocFeedbackHarvest = true;
    }

    // Kiểm tra project đã có đủ cấu hình delivery để chạy bước <paramref name="nextStage"/> chưa.
    // Trả về null nếu hợp lệ, hoặc kết quả lỗi tương ứng để controller hiển thị hướng dẫn cho TeamDev.
    private async Task<ApproveStageResult?> ValidateDeliveryConfigAsync(Guid projectId, WorkflowStageKey nextStage)
    {
        var project = await _db.Projects.AsNoTracking()
            .Select(p => new { p.Id, p.Name, p.IsUseBoschTemplate, p.BackendGitUrl, p.FrontendGitUrl })
            .FirstOrDefaultAsync(p => p.Id == projectId);
        if (project == null)
            return null; // project biến mất là tình huống bất thường khác; để luồng còn lại xử lý.

        // Khung Bosch là mặc định của dự án mới, nên "chưa cấu hình URL template" là ca thường gặp: chặn ngay ở
        // cổng để người duyệt đổi Generation Mode, thay vì enqueue một bước Architecture chắc chắn hỏng.
        if (nextStage == WorkflowStageKey.ArchitectureDesign && project.IsUseBoschTemplate && _boschTemplate != null
            && _boschTemplate.MissingTemplateKeys(
                WorkspacePathResolver.GetWorkspaceFolder(project.Id, project.Name),
                project.BackendGitUrl, project.FrontendGitUrl).Count > 0)
            return ApproveStageResult.MissingBoschTemplate;

        // Git URL chỉ cần ở bước cuối — push code và tạo Pull Request. Cần MẤY url thì hỏi
        // ProjectRepositoryLayout: khung Bosch tách backend/frontend thành hai repo nên phải đủ cả hai,
        // còn dự án không dùng khung Bosch sinh code vào một cây duy nhất nên chỉ có một repo đích —
        // đòi thêm Frontend Git ở đó là bắt điền một ô không đường nào đọc tới.
        if (nextStage != WorkflowStageKey.PullRequest)
            return null;

        var slots = ProjectRepositoryLayout.Resolve(
            project.IsUseBoschTemplate, project.BackendGitUrl, project.FrontendGitUrl);

        return ProjectRepositoryLayout.MissingRemotes(slots).Count > 0
            ? ApproveStageResult.MissingGitUrls
            : null;
    }

    private async Task<WorkflowRun?> FindPendingRunAsync(Guid projectId, Guid? runId)
    {
        var query = _db.WorkflowRuns
            .Where(x => x.ProjectId == projectId && x.Status == WorkflowRunStatus.WaitingForHuman);

        if (runId.HasValue)
            query = query.Where(x => x.Id == runId.Value);

        return await query.OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync();
    }

    private async Task<string> ResolveInputAsync(Guid projectId, WorkflowRun run, PipelineInputSource source)
    {
        if (source == PipelineInputSource.DesignSpec)
        {
            var spec = await _db.ProjectDocuments
                .Where(d => d.ProjectId == projectId
                            && d.VersionName != ProjectDocument.DraftVersion
                            && d.FileName == _artifactCatalog.AiDesignSpec.FileName)
                .OrderByDescending(d => d.CreatedAt)
                .FirstOrDefaultAsync();

            return spec?.Content ?? string.Empty;
        }

        // PreviousOutput: output của bước vừa hoàn tất (stage hiện tại của run).
        var lastOutput = await _db.AgentTasks
            .Where(t => t.WorkflowRunId == run.Id && t.Status == AgentTaskStatus.Completed)
            .OrderByDescending(t => t.FinishedAt)
            .Select(t => t.Output)
            .FirstOrDefaultAsync();

        return lastOutput ?? string.Empty;
    }
}
