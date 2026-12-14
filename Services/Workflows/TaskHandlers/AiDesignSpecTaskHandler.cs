using ICOGenerator.Localization;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Domain;
using ICOGenerator.Services.Requirements.Documents;

namespace ICOGenerator.Services.Workflows.TaskHandlers;

/// <summary>
/// Task <see cref="AgentTaskType.AiDesignSpec"/>:
/// Sinh AI Design Spec (sau khi Approve) chạy NỀN ở đây thay vì đồng bộ trong ApproveRequirementUseCase
/// (vốn làm treo màn hình chờ LLM). Run này một bước của BA; xong thì TỰ khởi động delivery workflow
/// dựng POC với nội dung spec vừa sinh — giữ nguyên hành vi cũ, chỉ khác là không treo UI.
/// </summary>
internal sealed class AiDesignSpecTaskHandler : IAgentTaskHandler
{
    private readonly IWorkflowProgressReporter _progress;

    public AiDesignSpecTaskHandler(IWorkflowProgressReporter progress)
    {
        _progress = progress;
    }

    public async Task HandleAsync(AgentTaskContext context, CancellationToken cancellationToken)
    {
        var (scope, db, task, _, _) = context;

        var specContent = await RunAiDesignSpecAsync(scope, task, cancellationToken);

        task.Status = AgentTaskStatus.Completed;
        task.Output = "AI Design Spec generated.";
        task.FinishedAt = DateTime.UtcNow;
        task.WorkflowRun.Status = WorkflowRunStatus.Completed;
        task.WorkflowRun.CurrentStage = WorkflowStageKey.Completed;
        task.WorkflowRun.FinishedAt = DateTime.UtcNow;

        await db.SaveChangesAsync(cancellationToken);

        // Spec đã sinh xong → tự khởi động delivery workflow dựng POC (giống bước cũ trong Approve).
        // Tạo run delivery TRƯỚC khi báo "completed" để khi UI reload (run Requirement hoàn tất),
        // panel delivery đã tồn tại và bắt đầu hiển thị tiến độ. task.Input giữ versionName.
        var orchestrator = scope.ServiceProvider.GetRequiredService<IWorkflowOrchestrator>();
        await orchestrator.StartDeliveryWorkflowAsync(task.ProjectId, task.Input, specContent);

        _progress.Report(task.WorkflowRunId, "completed", Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.4"));
    }

    private async Task<string> RunAiDesignSpecAsync(IServiceScope scope, AgentTask task, CancellationToken cancellationToken)
    {
        var docsService = scope.ServiceProvider.GetRequiredService<RequirementDocsService>();

        // task.Input mang versionName (V{n}) của requirement vừa được duyệt — phiên bản cần sinh spec.
        return await docsService.GenerateAiDesignSpecAsync(
            task.ProjectId,
            task.Input,
            onProgress: (kind, message, detail) => _progress.Report(task.WorkflowRunId, kind, message, detail),
            onToken: token => _progress.ReportToken(task.WorkflowRunId, token),
            workflowRunId: task.WorkflowRunId,
            cancellationToken: cancellationToken);
    }
}
