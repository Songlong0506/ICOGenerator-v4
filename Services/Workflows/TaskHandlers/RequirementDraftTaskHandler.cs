using ICOGenerator.Localization;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Domain;
using ICOGenerator.Services.Requirements.Documents;

namespace ICOGenerator.Services.Workflows.TaskHandlers;

/// <summary>
/// Task <see cref="AgentTaskType.RequirementAnalysis"/> (nút "Write Requirement"): soạn/cập nhật Product Brief qua
/// <see cref="ProductBriefDraftService"/> rồi HOÀN TẤT run — run phía yêu cầu không có cổng duyệt.
/// </summary>
internal sealed class RequirementDraftTaskHandler : IAgentTaskHandler
{
    private readonly IWorkflowProgressReporter _progress;

    public RequirementDraftTaskHandler(IWorkflowProgressReporter progress)
    {
        _progress = progress;
    }

    public async Task HandleAsync(AgentTaskContext context, CancellationToken cancellationToken)
    {
        var (scope, db, task, _, gateProgress) = context;

        var outcome = await RunRequirementDraftAsync(scope, gateProgress, task, cancellationToken);

        task.Status = AgentTaskStatus.Completed;
        task.Output = outcome == RequirementDraftOutcome.NeedsMoreInfo
            ? RequirementDraftMarkers.NeedsMoreInfo
            : "Requirement documents generated/updated.";
        task.FinishedAt = DateTime.UtcNow;
        task.WorkflowRun.Status = WorkflowRunStatus.Completed;
        task.WorkflowRun.CurrentStage = WorkflowStageKey.Completed;
        task.WorkflowRun.FinishedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(cancellationToken);
        gateProgress.Flush();
    }

    private async Task<RequirementDraftOutcome> RunRequirementDraftAsync(IServiceScope scope, DeferredProgress progress, AgentTask task, CancellationToken cancellationToken)
    {
        var draftService = scope.ServiceProvider.GetRequiredService<ProductBriefDraftService>();

        var outcome = await draftService.GenerateOrUpdateDraftAsync(
            task.ProjectId,
            onProgress: (kind, message, detail) => _progress.Report(task.WorkflowRunId, kind, message, detail),
            onToken: token => _progress.ReportToken(task.WorkflowRunId, token),
            workflowRunId: task.WorkflowRunId,
            cancellationToken: cancellationToken);

        // Mốc kết thúc của WORKER nói CHUYỂN TRẠNG THÁI (người dùng làm gì tiếp), KHÔNG lặp lại nội dung
        // mà service vừa báo ở mốc "final" (xem ProductBriefDraftService: "Đã tạo/cập nhật tài liệu." /
        // câu hỏi làm rõ). Trước đây hai tầng nói gần như y hệt nhau nên feed hiện hai dòng trùng liền kề.
        //
        // Nhánh NeedsMoreInfo phải nói ĐỦ HAI VIỆC người dùng còn phải làm. Bản trước viết "Đang chờ
        // anh/chị trả lời câu hỏi của BA trong khung chat ĐỂ VIẾT TIẾP TÀI LIỆU" — hứa một bước không tồn
        // tại: run này đã Completed, và KHÔNG đường nào tự khởi động lại vòng soạn khi người dùng trả lời
        // xong (nút "Write Requirement" là caller duy nhất của GenerateRequirementDraftUseCase ở màn hình
        // này — xem RequirementDraftTriggerCoverageTests). Người dùng trả lời rồi ngồi đợi một cái máy
        // không chạy, đúng cái bẫy mà requirement-chat.v4.md cấm BA tự đào bằng những câu "mình sẽ tổng
        // hợp lại rồi quay lại".
        progress.Report("completed",
            outcome == RequirementDraftOutcome.NeedsMoreInfo
                ? Loc.T("AgentTaskWorker.RunRequirementDraftAsync")
                : Loc.T("AgentTaskWorker.RunRequirementDraftAsync.2"));

        return outcome;
    }
}
