using ICOGenerator.Localization;
using ICOGenerator.Data;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Domain;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Builds;
using ICOGenerator.Services.Notifications;
using Microsoft.EntityFrameworkCore;
using ICOGenerator.Services.Repositories;
using ICOGenerator.Services.Requirements;

namespace ICOGenerator.Services.Workflows;

/// <summary>
/// Bước vừa chạy xong thì run đi đâu tiếp: cổng duyệt tuyến tính (<see cref="AdvanceLinearPipelineAsync"/>),
/// chu trình tự động quanh bước Implementation (cổng biên dịch ⇄ BuildFix) và quanh Testing (⇄ BugFix).
/// Các hàm CHỈ đổi trạng thái trên DbContext của người gọi (thêm task kế, đổi stage/status, thêm thông báo)
/// — không <c>SaveChangesAsync</c>; người gọi lưu một lần rồi <c>Flush</c> các mốc đã gom trong
/// <see cref="DeferredProgress"/>. Tách khỏi <see cref="AgentTaskWorker"/> để handler của các loại task
/// (<c>TaskHandlers/</c>) dùng chung.
/// </summary>
internal sealed class DeliveryPipelineAdvancer
{
    private readonly IWorkflowProgressReporter _progress;
    private readonly ILogger<DeliveryPipelineAdvancer> _logger;

    public DeliveryPipelineAdvancer(IWorkflowProgressReporter progress, ILogger<DeliveryPipelineAdvancer> logger)
    {
        _progress = progress;
        _logger = logger;
    }

    // Cổng duyệt tuyến tính: bước chạy xong thì DỪNG chờ người duyệt thay vì tự enqueue bước kế.
    // Bước kế chỉ được tạo khi user bấm duyệt (ApproveStageUseCase). CurrentStage giữ nguyên ở bước
    // vừa xong để biết đang chờ duyệt cái gì. Thông báo được Add vào cùng DbContext (không SaveChanges);
    // lần SaveChanges của người gọi lưu chúng atomic với lần chuyển trạng thái. Mốc tiến độ đi qua
    // DeferredProgress vì trạng thái mới chỉ nằm trong DB sau lần SaveChanges đó.
    internal static async Task AdvanceLinearPipelineAsync(DeferredProgress progress, INotificationService notifier, AgentTask task, CancellationToken cancellationToken)
    {
        var next = DeliveryPipeline.Next(task.WorkflowRun.CurrentStage);
        if (next is null)
        {
            progress.Report("completed", Loc.T("AgentTaskWorker.AdvanceLinearPipelineAsync"));
            CompleteRun(task.WorkflowRun);
            await notifier.NotifyRunCompletedAsync(task.WorkflowRun, cancellationToken);
        }
        else
        {
            // Cổng POC là điểm dừng của trang Requirements (user thường chỉ tới đây): chỉ báo POC đã tạo
            // xong, KHÔNG nêu bước kế (tài liệu kỹ thuật…) — các bước sau là việc của đội Dev ở Agent
            // Dashboard. Các cổng còn lại (dashboard/TeamDev) vẫn nêu bước kế cho rõ hành trình.
            var message = task.WorkflowRun.CurrentStage == WorkflowStageKey.PocPreview
                ? Loc.T("AgentTaskWorker.AdvanceLinearPipelineAsync.2", task.Title)
                : Loc.T("AgentTaskWorker.AdvanceLinearPipelineAsync.3", task.Title, next.Title);
            progress.Report("completed", message);
            task.WorkflowRun.Status = WorkflowRunStatus.WaitingForHuman;
            await notifier.NotifyGateOpenedAsync(task.WorkflowRun, next.Title, cancellationToken);
        }
    }

    // CỔNG BIÊN DỊCH quanh bước Implementation — chu trình tự động (không cổng duyệt), cùng khuôn với
    // Testing↔BugFix ở dưới. Trả về true nếu đã xử lý hand-off; false để các tầng sau lo.
    //   • Implementation/BuildFix xong, build ĐỎ, còn ngạch → giao Developer (BuildFix).
    //   • Build đỏ, hết ngạch                               → đi tiếp tới cổng duyệt, nói rõ là còn đỏ.
    //   • Build XANH hoặc bỏ qua                            → đi tiếp như bình thường.
    //   • Task không thuộc chu trình này                    → false ngay, không tốn gì.
    //
    // Vì sao chốt này phải là CODE chạy chứ không phải prompt nhắc: prompt bước Implementation chỉ
    // *khuyến khích* agent tự build, bước Testing cũng chỉ *có thể* build, còn TestVerdictParser coi
    // verdict không rõ là PASS — nên trước đây một dự án không biên dịch nổi vẫn đi thẳng tới bước tạo
    // Pull Request mà không tầng nào đỏ lên. Đây là bản cho code thật của tầng tự kiểm mà bước POC đã
    // có sẵn (AuditPocContent + PlaywrightPocRuntimeChecker).
    internal async Task<bool> TryAdvanceBuildGateAsync(DeferredProgress progress, IServiceScope scope, AppDbContext db,
        AgentTask task, Project project, IReadOnlyList<ProjectRepositorySlot> repositories, CancellationToken cancellationToken)
    {
        if (task.Type is not (AgentTaskType.Implementation or AgentTaskType.BuildFix))
            return false;

        var projectKey = WorkspacePathResolver.GetWorkspaceFolder(project.Id, project.Name);
        _progress.Report(task.WorkflowRunId, "build", Loc.T("AgentTaskWorker.TryAdvanceBuildGateAsync"));

        BuildVerificationResult result;
        try
        {
            // Cùng bộ kịch bản mà bản POC đã phải đạt — code thật phải đi qua đúng những đường đó.
            var uat = await scope.ServiceProvider.GetRequiredService<UatScenarioService>()
                .LoadAsync(project.Id, project.Name, cancellationToken);
            result = await scope.ServiceProvider.GetRequiredService<ImplementationBuildVerifier>()
                .VerifyAsync(projectKey, repositories,
                    (kind, message, detail) => _progress.Report(task.WorkflowRunId, kind, message, detail),
                    cancellationToken, uat.Scenarios);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Cổng hỏng KHÁC code hỏng. Một chốt chặn tự làm gãy run vì lỗi của chính nó thì tệ hơn là
            // không có chốt: công sức của cả bước Implementation mất trắng vì một lỗi hạ tầng.
            _logger.LogWarning(ex, "Build gate errored on task {TaskId} — skipping this grading pass.", task.Id);
            _progress.Report(task.WorkflowRunId, "info", Loc.T("AgentTaskWorker.TryAdvanceBuildGateAsync.2"), ex.Message);
            ReturnToImplementationStage(task);
            return false;
        }

        task.Output = await ComposeBuildHandoffAsync(db, task, result.Report, cancellationToken);

        _progress.Report(task.WorkflowRunId,
            result.Verdict == BuildVerdict.Fail ? "error" : "tool",
            Loc.T("AgentTaskWorker.TryAdvanceBuildGateAsync.3", result.Summary));

        if (result.Verdict == BuildVerdict.Fail)
        {
            var attempts = await db.AgentTasks.CountAsync(
                t => t.WorkflowRunId == task.WorkflowRunId && t.Type == AgentTaskType.BuildFix,
                cancellationToken);

            if (attempts < DeliveryPipeline.MaxBuildFixAttempts)
            {
                progress.Report("completed",
                    Loc.T("AgentTaskWorker.TryAdvanceBuildGateAsync.4", attempts + 1, DeliveryPipeline.MaxBuildFixAttempts));
                return await EnqueueFollowUpAsync(progress, db, task, DeliveryPipeline.BuildFixStep, result.Report, cancellationToken);
            }

            // Hết ngạch thì KHÔNG hủy run: code đã sinh vẫn còn giá trị và người duyệt là người quyết
            // định (duyệt để đọc tiếp, hay yêu cầu chỉnh sửa). Chỉ phải nói thật là nó còn đỏ.
            progress.Report("error",
                Loc.T("AgentTaskWorker.TryAdvanceBuildGateAsync.5", DeliveryPipeline.MaxBuildFixAttempts, BuildVerdictParser.ReportFileName));
        }

        ReturnToImplementationStage(task);
        return false;
    }

    // Bàn giao ra khỏi chu trình build. Ba mảnh, theo đúng thứ tự người đọc cần:
    //
    // 1. TÓM TẮT BÀN GIAO của bước Implementation (stack đã chọn, file chính, cách cài & chạy). Đây là
    //    thứ prompt hứa sẽ chuyển cho Tech Lead/Tester. Cổng duyệt resolve input bằng "output của task
    //    Completed MỚI NHẤT trong run", nên sau một vòng sửa lỗi biên dịch thì task mới nhất là BuildFix
    //    — mà tóm tắt của BuildFix chỉ kể các lỗi đã sửa. Không chở mảnh này theo thì hai bước sau mất
    //    hẳn phần mô tả sản phẩm. Bỏ khối báo cáo build CŨ dính trong đó (StripReport): một "BUILD: FAIL"
    //    lỗi thời nằm cạnh "BUILD: PASS" mới chỉ làm người đọc hoang mang.
    // 2. Tóm tắt của chính vòng sửa lỗi (nếu task này là BuildFix).
    // 3. Báo cáo của lượt chấm vừa rồi — kết thúc bằng dòng máy-đọc-được BUILD:.
    private static async Task<string> ComposeBuildHandoffAsync(AppDbContext db, AgentTask task, string report,
        CancellationToken cancellationToken)
    {
        var parts = new List<string>();

        if (task.Type == AgentTaskType.BuildFix)
        {
            var implementationHandoff = await db.AgentTasks
                .Where(t => t.WorkflowRunId == task.WorkflowRunId
                            && t.Type == AgentTaskType.Implementation
                            && t.Status == AgentTaskStatus.Completed)
                .OrderByDescending(t => t.FinishedAt)
                .Select(t => t.Output)
                .FirstOrDefaultAsync(cancellationToken);

            var stripped = BuildVerdictParser.StripReport(implementationHandoff);
            if (stripped.Length > 0)
                parts.Add(stripped);

            if (!string.IsNullOrWhiteSpace(task.Output))
                parts.Add("## Vòng sửa lỗi biên dịch" + Environment.NewLine + Environment.NewLine + task.Output.TrimEnd());
        }
        else if (!string.IsNullOrWhiteSpace(task.Output))
        {
            parts.Add(task.Output.TrimEnd());
        }

        parts.Add(report);
        return string.Join(Environment.NewLine + Environment.NewLine, parts);
    }

    // Chu trình sửa lỗi biên dịch kết thúc: trả CurrentStage về Implementation trước khi rơi xuống cổng
    // duyệt tuyến tính. Thiếu dòng này thì DeliveryPipeline.Next(BuildFix) trả null (BuildFix không nằm
    // trong Steps) và run bị đánh HOÀN TẤT ngay sau khi build xanh — mất sạch các bước Review/Test/PR.
    private static void ReturnToImplementationStage(AgentTask task)
    {
        if (task.WorkflowRun.CurrentStage == WorkflowStageKey.BuildFix)
            task.WorkflowRun.CurrentStage = DeliveryPipeline.ImplementationStep.Stage;
    }

    // Chu trình tự sửa lỗi quanh Testing — KHÔNG có cổng duyệt (đây là vòng tự động, set run về Queued
    // để worker tự nhặt bước kế). Trả về true nếu đã xử lý hand-off cho chu trình này; false để
    // AdvanceLinearPipeline lo (task không thuộc chu trình).
    //   • Testing FAIL còn ngạch  → giao Developer (BugFix).
    //   • Testing FAIL hết ngạch  → kết thúc run, báo còn lỗi để người xem lại.
    //   • Testing PASS/không rõ    → trả false (pipeline tuyến tính kết thúc run như cũ).
    //   • BugFix xong              → luôn chạy lại Testing để xác minh.
    internal async Task<bool> TryAdvanceTestFixCycleAsync(DeferredProgress progress, AppDbContext db, AgentTask task, INotificationService notifier, CancellationToken cancellationToken)
    {
        if (task.Type == AgentTaskType.Testing)
        {
            if (TestVerdictParser.Parse(task.Output) != TestVerdict.Fail)
                return false;

            var fixAttempts = await db.AgentTasks.CountAsync(
                t => t.WorkflowRunId == task.WorkflowRunId && t.Type == AgentTaskType.BugFix,
                cancellationToken);

            if (fixAttempts >= DeliveryPipeline.MaxBugFixAttempts)
            {
                progress.Report("completed",
                    Loc.T("AgentTaskWorker.TryAdvanceTestFixCycleAsync", DeliveryPipeline.MaxBugFixAttempts));
                CompleteRun(task.WorkflowRun);
                await notifier.NotifyRunCompletedAsync(task.WorkflowRun, cancellationToken);
                return true;
            }

            progress.Report("completed",
                Loc.T("AgentTaskWorker.TryAdvanceTestFixCycleAsync.2", fixAttempts + 1, DeliveryPipeline.MaxBugFixAttempts));
            return await EnqueueFollowUpAsync(progress, db, task, DeliveryPipeline.BugFixStep, task.Output ?? string.Empty, cancellationToken);
        }

        if (task.Type == AgentTaskType.BugFix)
        {
            progress.Report("completed", Loc.T("AgentTaskWorker.TryAdvanceTestFixCycleAsync.3"));
            return await EnqueueFollowUpAsync(progress, db, task, DeliveryPipeline.TestingStep, task.Output ?? string.Empty, cancellationToken);
        }

        return false;
    }

    // Enqueue task cho bước kế trong chu trình và đẩy run về Queued (worker tự nhặt — không cổng duyệt).
    // Thiếu agent cho vai cần thiết thì đánh Failed có thông báo rõ. Luôn trả true: đã xử lý hand-off.
    private static async Task<bool> EnqueueFollowUpAsync(DeferredProgress progress, AppDbContext db, AgentTask previous, PipelineStep step, string input, CancellationToken cancellationToken)
    {
        var agentId = await db.Agents
            .Where(a => a.RoleKey == step.Role)
            .Select(a => (Guid?)a.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (agentId is null)
        {
            progress.Report("error", Loc.T("AgentTaskWorker.EnqueueFollowUpAsync", step.Role, step.Title));
            FailRun(previous.WorkflowRun);
            return true;
        }

        db.AgentTasks.Add(new AgentTask
        {
            WorkflowRunId = previous.WorkflowRunId,
            ProjectId = previous.ProjectId,
            AgentId = agentId,
            Type = step.TaskType,
            Status = AgentTaskStatus.Queued,
            Title = step.Title,
            Input = input
        });

        previous.WorkflowRun.CurrentStage = step.Stage;
        previous.WorkflowRun.Status = WorkflowRunStatus.Queued;
        return true;
    }

    internal static void CompleteRun(WorkflowRun run)
    {
        run.Status = WorkflowRunStatus.Completed;
        run.CurrentStage = WorkflowStageKey.Completed;
        run.FinishedAt = DateTime.UtcNow;
    }

    internal static void FailRun(WorkflowRun run)
    {
        run.Status = WorkflowRunStatus.Failed;
        run.CurrentStage = WorkflowStageKey.Failed;
        run.FinishedAt = DateTime.UtcNow;
    }
}
