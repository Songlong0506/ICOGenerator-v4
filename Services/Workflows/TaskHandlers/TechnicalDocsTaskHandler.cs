using ICOGenerator.Domain.Enums;
using ICOGenerator.Domain;
using ICOGenerator.Services.Requirements.Documents;

namespace ICOGenerator.Services.Workflows.TaskHandlers;

/// <summary>
/// Task <see cref="AgentTaskType.TechnicalDocs"/>:
/// Tài liệu kỹ thuật là BƯỚC 2 của Delivery Pipeline (sau POC): chạy qua RequirementDocsService
/// (sinh BRD/SRS/FSD/UserStories từ Product Brief + AI Design Spec) thay vì agent+prompt chung,
/// rồi rơi về cổng duyệt tuyến tính như mọi bước — KHÔNG hoàn tất run.
/// </summary>
internal sealed class TechnicalDocsTaskHandler : IAgentTaskHandler
{
    private readonly IWorkflowProgressReporter _progress;

    public TechnicalDocsTaskHandler(IWorkflowProgressReporter progress)
    {
        _progress = progress;
    }

    public async Task HandleAsync(AgentTaskContext context, CancellationToken cancellationToken)
    {
        var (scope, db, task, notifier, gateProgress) = context;

        await RunTechnicalDocsAsync(scope, task, cancellationToken);

        task.Status = AgentTaskStatus.Completed;
        task.Output = "Technical documents generated.";
        task.FinishedAt = DateTime.UtcNow;
        await DeliveryPipelineAdvancer.AdvanceLinearPipelineAsync(gateProgress, notifier, task, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        gateProgress.Flush();
    }

    // Không phát mốc "completed" ở đây: RequirementDocsService đã báo mốc "final" (đã tạo bộ tài liệu
    // nào), còn AdvanceLinearPipelineAsync ngay sau lời gọi này phát mốc chuyển trạng thái (chờ duyệt
    // sang bước nào / workflow hoàn tất). Thêm một mốc nữa là dòng thứ ba nói lại cùng một việc.
    private async Task RunTechnicalDocsAsync(IServiceScope scope, AgentTask task, CancellationToken cancellationToken)
    {
        var docsService = scope.ServiceProvider.GetRequiredService<RequirementDocsService>();

        // Task chỉnh sửa mang nhận xét của người duyệt — BA sẽ cập nhật bộ tài liệu hiện có theo
        // nhận xét (prompt TechnicalDocs vốn đã ở dạng "update", chỉ cần thêm khối yêu cầu sửa).
        await docsService.GenerateTechnicalDocsAsync(
            task.ProjectId,
            onProgress: (kind, message, detail) => _progress.Report(task.WorkflowRunId, kind, message, detail),
            onToken: token => _progress.ReportToken(task.WorkflowRunId, token),
            workflowRunId: task.WorkflowRunId,
            revisionFeedback: task.RevisionFeedback,
            cancellationToken: cancellationToken);
    }
}
