using ICOGenerator.Localization;
using System.Collections.Concurrent;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Domain;
using ICOGenerator.Services.Agents;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Builds;
using ICOGenerator.Services.Common;
using ICOGenerator.Services.Notifications;
using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Tools;
using Microsoft.EntityFrameworkCore;
using ICOGenerator.Services.Poc;
using ICOGenerator.Services.Learning;
using ICOGenerator.Services.Repositories;
using ICOGenerator.Services.Requirements.Documents;
using ICOGenerator.Services.Requirements.Sources;

namespace ICOGenerator.Services.Workflows;

public class AgentTaskWorker : BackgroundService
{
    // Trần cứng cho Workers:MaxConcurrentAgentTasks — mỗi task là một agent run dài (nhiều lời gọi
    // LLM), chạy quá nhiều task song song chỉ dồn nghẽn về endpoint model.
    private const int MaxConfigurableConcurrency = 16;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<AgentTaskWorker> _logger;
    private readonly IWorkflowProgressReporter _progress;
    private readonly IWebHostEnvironment _environment;
    private readonly int _maxConcurrentTasks;

    // Task đang bay (taskId → Task xử lý) và project đang bận. Dispatcher (vòng ExecuteAsync) là người
    // ghi/dọn duy nhất của _inFlight; _busyProjects được chính task xử lý gỡ trong finally khi xong —
    // ConcurrentDictionary vì hai việc đó xảy ra trên thread khác nhau.
    private readonly ConcurrentDictionary<Guid, Task> _inFlight = new();
    private readonly ConcurrentDictionary<Guid, byte> _busyProjects = new();

    public AgentTaskWorker(IServiceScopeFactory scopeFactory, ILogger<AgentTaskWorker> logger, IWorkflowProgressReporter progress, IWebHostEnvironment environment, IConfiguration configuration)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _progress = progress;
        _environment = environment;
        // Mặc định 1 = giữ nguyên hành vi tuần tự cũ (an toàn cho LLM tự host một model). Tăng lên khi
        // endpoint model chịu được nhiều request song song để các PROJECT khác nhau không phải xếp hàng
        // chờ nhau cả một bước Implementation dài — trong MỘT project task vẫn luôn chạy tuần tự.
        _maxConcurrentTasks = Math.Clamp(configuration.GetValue("Workers:MaxConcurrentAgentTasks", 1), 1, MaxConfigurableConcurrency);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await DispatchQueuedTasksAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed while dispatching queued workflow agent tasks.");
            }

            // Catch the shutdown cancellation here instead of letting it escape
            // ExecuteAsync (which the host treats as a crash); shutdown becomes a clean exit.
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        // Shutdown: chờ các task đang bay unwind (chúng quan sát stoppingToken nên dừng nhanh). Task bị
        // ngắt giữa chừng để nguyên Running — reaper của DbInitializer re-queue ở lần khởi động sau,
        // đúng ngữ nghĩa cũ khi worker tuần tự bị ngắt.
        try
        {
            await Task.WhenAll(_inFlight.Values.ToArray());
        }
        catch
        {
            // Mỗi task tự xử lý/log lỗi của nó; ở đây chỉ cần không để exception thoát khỏi ExecuteAsync.
        }
    }

    // Nhặt các task Queued (cũ nhất trước) và giao cho tối đa MaxConcurrentAgentTasks task chạy SONG
    // SONG — nhưng mỗi project chỉ một task tại một thời điểm: hai run của cùng project (vd hai lần bấm
    // "Write Requirement" liên tiếp) ghi lên cùng workspace, chạy chồng sẽ giẫm file của nhau.
    private async Task DispatchQueuedTasksAsync(CancellationToken stoppingToken)
    {
        // Dọn entry đã xong (dispatcher là người ghi duy nhất của _inFlight nên dọn ở đây là đủ).
        foreach (var entry in _inFlight)
            if (entry.Value.IsCompleted)
                _inFlight.TryRemove(entry.Key, out _);

        var slots = _maxConcurrentTasks - _inFlight.Count;
        if (slots <= 0)
            return;

        var candidates = await SelectCandidatesAsync(slots, stoppingToken);

        foreach (var candidate in candidates)
        {
            // Giữ chỗ project TRƯỚC khi spawn để nhịp dispatch sau không chọn thêm task cùng project.
            if (!_busyProjects.TryAdd(candidate.ProjectId, 0))
                continue;

            _inFlight[candidate.TaskId] = RunOneAsync(candidate.TaskId, candidate.ProjectId, stoppingToken);
        }
    }

    private sealed record QueuedCandidate(Guid TaskId, Guid ProjectId);

    private async Task<IReadOnlyList<QueuedCandidate>> SelectCandidatesAsync(int slots, CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var busyProjects = _busyProjects.Keys.ToArray();

        // Lấy dư một chút (slots × 4) rồi mới gom một-task-mỗi-project trong RAM: một project dồn nhiều
        // task Queued liên tiếp sẽ không chiếm hết danh sách ứng viên của các project khác.
        var rows = await db.AgentTasks
            .AsNoTracking()
            .Where(x => x.Status == AgentTaskStatus.Queued && !busyProjects.Contains(x.ProjectId))
            .OrderBy(x => x.CreatedAt)
            .Select(x => new { x.Id, x.ProjectId })
            .Take(slots * 4)
            .ToListAsync(cancellationToken);

        return rows
            .DistinctBy(x => x.ProjectId)
            .Take(slots)
            .Select(x => new QueuedCandidate(x.Id, x.ProjectId))
            .ToList();
    }

    // Chạy TRỌN một task: tự xử lý mọi lỗi (không bao giờ ném ra ngoài — dispatcher không await nó tại
    // chỗ) và luôn trả "chỗ" project khi xong để nhịp dispatch sau nhặt tiếp task kế của project đó.
    private async Task RunOneAsync(Guid taskId, Guid projectId, CancellationToken cancellationToken)
    {
        try
        {
            await ProcessClaimedTaskAsync(taskId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // App shutting down mid-task: leave it Running and let the startup reaper re-queue it on the
            // next launch, instead of recording a misleading Failed for work that was merely interrupted.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed while processing workflow agent task {TaskId}.", taskId);
        }
        finally
        {
            _busyProjects.TryRemove(projectId, out _);
        }
    }

    private async Task ProcessClaimedTaskAsync(Guid taskId, CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var agentRunService = scope.ServiceProvider.GetRequiredService<AgentRunService>();
        var notifier = scope.ServiceProvider.GetRequiredService<INotificationService>();

        // Chỉ nhận task còn Queued — giữa lúc dispatcher chọn và lúc này, task có thể đã bị xử lý nơi khác.
        var task = await db.AgentTasks
            .Include(x => x.WorkflowRun)
            .FirstOrDefaultAsync(x => x.Id == taskId && x.Status == AgentTaskStatus.Queued, cancellationToken);

        if (task == null)
            return;

        if (task.AgentId == null)
        {
            task.Status = AgentTaskStatus.Failed;
            task.Error = "No agent is assigned to this task.";
            task.FinishedAt = DateTime.UtcNow;
            FailRun(task.WorkflowRun);
            await notifier.NotifyRunFailedAsync(task.WorkflowRun, task.Error, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            // Báo SAU khi lưu: xem DeferredProgress — mốc đổi trạng thái phát trước SaveChanges thì UI
            // đọc lại status và thấy trạng thái cũ.
            _progress.Report(task.WorkflowRunId, "error", Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync"));
            return;
        }

        // CLAIM nguyên tử Queued → Running qua concurrency token (AgentTask.Status): một dispatch khác
        // (hoặc instance app khác trong tương lai) đã nhặt trước thì bên thua lặng lẽ bỏ qua — không bao
        // giờ hai bên cùng chạy một task. Claim nằm NGOÀI khối try bên dưới để thua claim không bị đánh
        // nhầm thành task Failed.
        task.Status = AgentTaskStatus.Running;
        task.StartedAt = DateTime.UtcNow;
        task.Attempt += 1;
        task.WorkflowRun.Status = WorkflowRunStatus.Running;
        task.WorkflowRun.StartedAt ??= DateTime.UtcNow;
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return;
        }

        // BỘ NHỚ YÊU CẦU: các cổng DUYỆT (duyệt Product Brief, duyệt bản demo) chỉ ghi
        // hàng đợi rồi trả về ngay — chúng chạy đồng bộ trong request HTTP nên không được gọi LLM. Đây là
        // chỗ các hàng đợi đó thật sự được chắt lọc: một dòng gọi, không cần biết bước nào vừa duyệt (mỗi
        // đường tự gác hàng đợi của mình). Gọi ở ĐÂY vì DbContext vừa lưu xong claim nên đang sạch, và
        // trước khi task chạy thì một task lỗi giữa chừng cũng không nuốt mất bài học. Fail-open bên trong.
        await scope.ServiceProvider.GetRequiredService<RequirementMemoryHarvester>()
            .DrainAsync(task.ProjectId, cancellationToken);

        // Các mốc "đổi trạng thái run" của task này được gom ở đây và chỉ phát SAU khi trạng thái mới đã
        // được lưu (xem DeferredProgress).
        var gateProgress = new DeferredProgress(_progress, task.WorkflowRunId);

        try
        {
            _progress.Report(task.WorkflowRunId, "start", Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.3", task.Title, (task.Attempt > 1 ? Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.2", task.Attempt) : "")));

            if (task.Type == AgentTaskType.RequirementAnalysis)
            {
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
                return;
            }

            // Sinh AI Design Spec (sau khi Approve) chạy NỀN ở đây thay vì đồng bộ trong ApproveRequirementUseCase
            // (vốn làm treo màn hình chờ LLM). Run này một bước của BA; xong thì TỰ khởi động delivery workflow
            // dựng POC với nội dung spec vừa sinh — giữ nguyên hành vi cũ, chỉ khác là không treo UI.
            if (task.Type == AgentTaskType.AiDesignSpec)
            {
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
                return;
            }

            // Tài liệu kỹ thuật là BƯỚC 2 của Delivery Pipeline (sau POC): chạy qua RequirementDocsService
            // (sinh BRD/SRS/FSD/UserStories từ Product Brief + AI Design Spec) thay vì agent+prompt chung,
            // rồi rơi về cổng duyệt tuyến tính như mọi bước — KHÔNG hoàn tất run.
            if (task.Type == AgentTaskType.TechnicalDocs)
            {
                await RunTechnicalDocsAsync(scope, task, cancellationToken);

                task.Status = AgentTaskStatus.Completed;
                task.Output = "Technical documents generated.";
                task.FinishedAt = DateTime.UtcNow;
                await AdvanceLinearPipelineAsync(gateProgress, notifier, task, cancellationToken);
                await db.SaveChangesAsync(cancellationToken);
                gateProgress.Flush();
                return;
            }

            var project = await db.Projects.AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == task.ProjectId, cancellationToken)
                ?? throw new InvalidOperationException(Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.5", task.ProjectId));

            // CHẠY TIẾP hay CHẠY MỚI. Task này từng chạy (Retry sau khi Failed, hoặc reaper re-queue sau khi
            // app restart) và lượt agent của nó đã xong ít nhất một bước ⇒ có checkpoint: hội thoại agent
            // được khôi phục và chạy tiếp đúng bước bị hỏng, thay vì dựng lại từ đầu và trả lại toàn bộ số
            // token đã tiêu. Quyết định MỘT lần ở đây vì mọi khâu chuẩn bị "cho một lượt mới" bên dưới
            // (ghi đè bản demo về template, sinh lại UAT, đường dựng một lượt) đều phải theo đúng nó: sản
            // phẩm của các bước đã xong nằm trên đĩa, chuẩn bị lại là xoá chính thứ hội thoại đang nói tới.
            // Task CHỈNH SỬA là một AgentTask mới nên không bao giờ thừa hưởng checkpoint của vòng trước.
            var checkpoints = scope.ServiceProvider.GetRequiredService<AgentRunCheckpointStore>();
            var resumeFrom = await checkpoints.TryLoadAsync(task.Id, cancellationToken);
            if (resumeFrom != null)
                _progress.Report(task.WorkflowRunId, "setup",
                    Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.18", resumeFrom.CompletedSteps, resumeFrom.CompletedSteps + 1));

            // Vòng DỰNG MỚI của POC theo nghĩa "bắt đầu từ template trống": không phải vòng chỉnh sửa, và
            // cũng không phải chạy tiếp một lượt dựng đang dở.
            var freshPocBuild = task.Type == AgentTaskType.PocPreview && task.RevisionFeedback == null && resumeFrom == null;

            // Kịch bản nghiệm thu (UAT) của bước POC — sinh TRƯỚC khi agent đặt bút, không phải sau. Trước
            // đây bộ này sinh sau khi POC dựng xong và chỉ để NGƯỜI đọc trên trang review, nên Developer
            // agent dựng POC mà không biết mình sẽ bị nghiệm thu bằng đường đi nào, còn mọi assertion máy
            // chạy đều do chính agent viết (cùng tác giả, cùng cách hiểu, sai cùng nhau). Sinh trước ⇒ nó
            // vừa là ĐÍCH trong prompt, vừa là cổng đối chiếu độc lập ở AuditPocContent.
            UatScenarioSet? uatScenarios = null;

            // Quy ước trình bày đã chốt của dự án — các góp ý giao diện người dùng đã ghim ở những vòng
            // trước và Dev đã sửa theo. Bản demo mang chúng bị EnsureDesignAssetsAsync ghi đè về template
            // ở mỗi vòng dựng mới, nên đây là đường DUY NHẤT chúng còn tới được agent.
            PocUiConventionSet? uiConventions = null;

            // Ghi chú chỉnh trình bày bị HOÃN ở lượt gửi trước (cùng lượt đó có ghi chú đi đường tài liệu,
            // nên bản demo cũ sắp bị thay). Chỉ vòng DỰNG MỚI mang chúng — vòng chỉnh sửa đã có ghi chú
            // của riêng nó và đang vá đúng bản demo người dùng vừa xem. Xem PocDeferredFeedbackService.
            IReadOnlyList<PocComment> deferredPocComments = Array.Empty<PocComment>();

            // POC template chỉ cần cho bước POC preview.
            if (task.Type == AgentTaskType.PocPreview)
            {
                // Task CHỈNH SỬA giữ nguyên POC hiện có để agent sửa theo nhận xét — re-seed ở đây
                // sẽ ghi đè poc-demo.html về placeholder và xoá sạch sản phẩm lần trước. Lượt CHẠY TIẾP
                // cũng vậy: các màn hình đã dựng ở lần thử trước nằm trong chính file đó.
                if (freshPocBuild)
                {
                    _progress.Report(task.WorkflowRunId, "setup", Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.6"));
                    await EnsureDesignAssetsAsync(scope, db, task.ProjectId);
                }

                // Đưa AI Design Spec của run này (task.Input) cho AuditPocContent qua WorkspaceTools
                // CÙNG SCOPE (agentRunService và tool registry cùng resolve instance scoped này), để
                // audit đối chiếu ĐỘ PHỦ so với spec — màn hình thiếu, business rule chưa chạy —
                // thay vì chỉ soát wiring nội bộ rồi "OK" trên một POC mới phủ nửa spec.
                var pocTools = scope.ServiceProvider.GetRequiredService<WorkspaceTools>();
                pocTools.SetPocSpec(task.Input);
                // Bối cảnh cho tầng Visual QA (agent UI/UX vision chấm ảnh): spec gốc + project/run để log.
                pocTools.SetPocReviewContext(task.Input, task.ProjectId, task.WorkflowRunId);
                // Dữ liệu mẫu THẬT (Excel/Word người dùng đính kèm) làm chuẩn đối chiếu cho audit: cùng
                // nguồn đã nạp vào prompt sinh spec, giờ dùng để KIỂM CHỨNG POC có demo bằng danh mục của
                // đơn vị yêu cầu không — thay vì chỉ hy vọng prompt được nghe lời.
                pocTools.SetPocRealSampleData(
                    await RealSampleDataReader.ReadAsync(db, task.ProjectId, cancellationToken));

                // Vòng CHỈNH SỬA dùng lại bộ kịch bản đã sinh (spec không đổi) — sinh lại chỉ tốn một lời
                // gọi LLM và làm lệch đích giữa hai vòng. Fail-open: sinh lỗi ⇒ bộ rỗng, mọi tầng UAT tự bỏ qua.
                // Lượt CHẠY TIẾP cũng dùng lại: hội thoại đã khôi phục được viết theo đúng bộ kịch bản cũ.
                // Lượt DỰNG MỚI chỉ sinh lại khi spec đã đổi kể từ lần sinh trước (vd. Thử lại sau khi lần trước
                // chết ngay lời gọi model đầu tiên — chưa có checkpoint nên đó là một lượt mới).
                var uatService = scope.ServiceProvider.GetRequiredService<UatScenarioService>();
                if (freshPocBuild)
                {
                    if (await uatService.IsCurrentAsync(task.ProjectId, project.Name, task.Input, cancellationToken))
                    {
                        _progress.Report(task.WorkflowRunId, "setup", Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.19"));
                    }
                    else
                    {
                        _progress.Report(task.WorkflowRunId, "tool", Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.7"));
                        await uatService.TryGenerateAsync(task.ProjectId, task.Input, task.WorkflowRunId, cancellationToken);
                    }
                }

                uatScenarios = await uatService.LoadAsync(task.ProjectId, project.Name, cancellationToken);
                pocTools.SetPocUatScenarios(uatScenarios);
                if (uatScenarios.Scenarios.Count > 0)
                    _progress.Report(task.WorkflowRunId, "setup",
                        Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.8", uatScenarios.Scenarios.Count));

                // Nạp cho CẢ vòng dựng mới lẫn vòng chỉnh sửa: vòng dựng mới cần để không đánh rơi các
                // góp ý cũ, vòng chỉnh sửa cần để không vô tình gỡ bỏ chính chúng khi sửa việc khác.
                uiConventions = await scope.ServiceProvider.GetRequiredService<PocUiConventionService>()
                    .LoadAsync(task.ProjectId, project.Name, cancellationToken);
                if (uiConventions.Conventions.Count > 0)
                    _progress.Report(task.WorkflowRunId, "setup",
                        Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.9", uiConventions.Conventions.Count));

                if (task.RevisionFeedback == null)
                {
                    deferredPocComments = await scope.ServiceProvider.GetRequiredService<PocDeferredFeedbackService>()
                        .LoadAsync(task.ProjectId, cancellationToken);
                    if (deferredPocComments.Count > 0)
                        _progress.Report(task.WorkflowRunId, "setup",
                            Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.10", deferredPocComments.Count));
                }
            }

            // Generation Mode do TeamDev chọn ở Agent Dashboard. Cổng Approve đã chặn pipeline đi quá POC
            // khi giá trị còn null, nên tới các bước Architecture/Implementation nó luôn đã được chốt;
            // null ở đây chỉ là phòng thủ và được coi như "không dùng Bosch" để cả seeding lẫn prompt nhất quán.
            var useBoschTemplate = project.IsUseBoschTemplate == true;

            // REPO ĐÍCH của dự án. Tra KHÔNG điều kiện vì Resolve là hàm thuần (không chạm đĩa) và cổng
            // biên dịch — chạy sau bước Implementation VÀ sau mỗi vòng BuildFix — cũng cần đúng danh
            // sách thư mục này để biết build cái gì.
            var repositories = ProjectRepositoryLayout.Resolve(useBoschTemplate, project.BackendGitUrl, project.FrontendGitUrl);
            // Nhánh đích + tài khoản Git của dự án (popup Config delivery) — dùng chung cho seeder và GitTools.
            var gitSettings = ProjectGitSettings.From(project);

            // DỰNG repo (git init/clone + remote + danh tính commit) thì chỉ ở bước Implementation (agent
            // sắp ghi code vào đó) và kiểm lại ở bước Pull Request — hai lý do cho lần kiểm thứ hai:
            // workspace tạo trước khi có cơ chế này chưa có repo nào, và Git URL chỉ bị cổng duyệt đòi ở
            // ngay trước bước PR nên nó có thể vừa mới được điền sau khi code đã sinh xong. Seeder
            // idempotent nên lần hai gần như miễn phí.
            if (task.Type is AgentTaskType.Implementation or AgentTaskType.PullRequest)
            {
                var workspaceKey = WorkspacePathResolver.GetWorkspaceFolder(project.Id, project.Name);

                _progress.Report(task.WorkflowRunId, "setup", Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.11"));
                var repoSummary = await scope.ServiceProvider.GetRequiredService<ProjectRepositorySeeder>()
                    .SeedAsync(workspaceKey, repositories, gitSettings, cancellationToken);
                // GitTools là scoped: instance agent sắp dùng chính là instance này.
                scope.ServiceProvider.GetRequiredService<GitTools>().SetProjectGit(gitSettings);
                _progress.Report(task.WorkflowRunId, "setup", Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.12", repoSummary));

                // Bosch template: đổ bộ khung chuẩn (.NET + Angular) vào repo còn TRỐNG, để bước
                // Implementation code THÊM vào skeleton thay vì dựng khung từ đầu. Chạy SAU seeder repo:
                // skeleton là nội dung đổ vào repo của dự án, không phải repo thay thế nó.
                if (task.Type == AgentTaskType.Implementation && useBoschTemplate)
                {
                    _progress.Report(task.WorkflowRunId, "setup", Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.13"));
                    var seedSummary = await scope.ServiceProvider.GetRequiredService<BoschTemplateSeeder>()
                        .SeedAsync(workspaceKey, cancellationToken);
                    _progress.Report(task.WorkflowRunId, "setup", $"Bosch skeleton: {seedSummary}");
                }
            }

            // Khối liệt kê repo chỉ có nghĩa ở bước BÀN GIAO: nó bảo agent chạy CreateBranch/GitCommit/
            // OpenPullRequest cho từng repo. Bước Implementation đã biết thư mục code của mình từ chính
            // prompt của nó, và nhận thêm khối này chỉ mời nó tạo PR sớm một bước.
            var repositoriesBlock = task.Type == AgentTaskType.PullRequest
                ? ProjectRepositoryLayout.BuildPromptBlock(repositories, gitSettings.BaseBranch)
                : string.Empty;

            // Task chỉnh sửa: kèm bàn giao của lần gần nhất vào prompt để agent biết mình đã làm gì
            // (sản phẩm thật vẫn nằm trong workspace; đây chỉ là phần tóm tắt bàn giao).
            var previousOutput = task.RevisionFeedback == null
                ? null
                : await db.AgentTasks
                    .Where(t => t.WorkflowRunId == task.WorkflowRunId
                                && t.Type == task.Type
                                && t.Status == AgentTaskStatus.Completed
                                && t.Id != task.Id)
                    .OrderByDescending(t => t.FinishedAt ?? t.CreatedAt)
                    .ThenByDescending(t => t.CreatedAt)
                    .Select(t => t.Output)
                    .FirstOrDefaultAsync(cancellationToken);

            var promptBuilder = scope.ServiceProvider.GetRequiredService<WorkflowTaskPromptBuilder>();
            var prompt = promptBuilder.Build(task.Type, task.Input, useBoschTemplate, task.RevisionFeedback, previousOutput,
                UatScenarioService.BuildPromptBlock(uatScenarios),
                PocUiConventionService.BuildPromptBlock(uiConventions),
                repositoriesBlock,
                PocDeferredFeedbackService.BuildPromptBlock(deferredPocComments));
            var maxSteps = DeliveryPipeline.Find(task.WorkflowRun.CurrentStage)?.MaxSteps ?? 6;

            // Bước POC: ngân sách suy theo SỐ MÀN HÌNH của spec (task.Input) thay vì một con số cứng —
            // mỗi màn hình tốn ít nhất một call AppendPocContent, nên spec lớn cạn bước giữa chừng và audit
            // báo thiếu màn hình mà không còn lượt nào để sửa. Chỉ nới lên, không siết xuống.
            if (task.Type == AgentTaskType.PocPreview)
            {
                var screenCount = PocSpec.Parse(task.Input).Screens.Count;
                maxSteps = DeliveryPipeline.PocStepBudget(screenCount);
                if (screenCount > 0)
                    _progress.Report(task.WorkflowRunId, "setup",
                        Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.14", screenCount, maxSteps));
            }

            // POC được dựng qua VÀI call (SetPocContent cho nhóm màn đầu, rồi các AppendPocContent mỗi call gom
            // vài màn) để không call nào phải chứa cả trang và bị cắt do giới hạn token/thời gian của một lời
            // gọi (gateway đứng trước endpoint có thể cắt ở vài phút). Agent tự nối hết các phần rồi kết thúc;
            // mỗi call ghi thẳng ra đĩa nên phần đã dựng vẫn được giữ kể cả khi chạm giới hạn bước.
            var output = await agentRunService.RunAsync(
                task.ProjectId,
                task.AgentId.Value,
                prompt,
                maxSteps,
                onProgress: (kind, message, detail) => _progress.Report(task.WorkflowRunId, kind, message, detail),
                onToken: token => _progress.ReportToken(task.WorkflowRunId, token),
                workflowRunId: task.WorkflowRunId,
                cancellationToken: cancellationToken,
                // Vòng DỰNG MỚI của POC: chỉ bộ tool POC (xem WorkspaceTools.PocBuildToolNames). Vòng chỉnh sửa
                // giữ đủ tool vì phải đọc được bản demo đang có.
                overrides: task.Type == AgentTaskType.PocPreview && task.RevisionFeedback == null
                    ? new AgentRunOverrides(AllowedTools: WorkspaceTools.PocBuildToolNames)
                    : null,
                // Checkpoint bền theo task: ghi quanh mỗi lời gọi model; có resumeFrom ⇒ chạy tiếp (prompt
                // ở trên bị bỏ qua — hội thoại đã khôi phục mang sẵn prompt gốc của lần chạy đầu).
                checkpoint: new AgentRunCheckpointScope(task.Id, resumeFrom));

            // Nếu agent đạt giới hạn số bước mà chưa hoàn tất (chưa gọi tool tạo deliverable),
            // coi là thất bại để báo lỗi rõ thay vì ghi nhận Completed sai lệch.
            if (string.Equals(output, AgentRunService.MaxStepsReachedResult, StringComparison.Ordinal))
            {
                // Cạn cả trần cứng mà không ra kết quả: chạy TIẾP hội thoại này chỉ lặp lại đúng ngõ cụt đó
                // (không còn bước nào để cấp). Bỏ checkpoint để "Thử lại" là một lượt mới với ngân sách mới.
                await DropCheckpointAsync(checkpoints, task.Id);
                throw new InvalidOperationException(
                    task.Type == AgentTaskType.PocPreview
                        ? Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.15")
                        : Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.16", task.Title));
            }

            // CỔNG KỊCH BẢN NGHIỆM THU: bản demo chỉ tới cổng duyệt (tức tới tay người dùng) sau khi MÁY đã tự
            // chạy hết bộ UAT trên nó — còn kịch bản gãy thì giao lại Developer sửa ngay trong task này rồi kiểm
            // lại. Áp cho mọi lượt POC: dựng mới, chạy tiếp, và cả vòng "Yêu cầu chỉnh sửa" (một bản vá theo
            // ghi chú có thể làm gãy kịch bản đang đạt). Xem PocUatGate.
            if (task.Type == AgentTaskType.PocPreview)
                output = await EnforcePocUatGateAsync(scope, agentRunService, promptBuilder, task, output,
                    UatScenarioService.BuildPromptBlock(uatScenarios),
                    PocUiConventionService.BuildPromptBlock(uiConventions),
                    cancellationToken);

            task.Status = AgentTaskStatus.Completed;
            task.Output = output;
            task.FinishedAt = DateTime.UtcNow;

            // Chụp lại bản POC vừa dựng xong. Vòng "Yêu cầu chỉnh sửa" kế tiếp GHI ĐÈ thẳng lên
            // poc-demo.html, nên đây là lúc DUY NHẤT còn giữ được bản này — không có nó, người nghiệm thu
            // ở vòng sau không mở lại được bản họ vừa xem để đối chiếu. Fail-open bên trong PocSnapshots.
            if (task.Type == AgentTaskType.PocPreview)
            {
                var resolver = scope.ServiceProvider.GetRequiredService<WorkspacePathResolver>();
                var projectKey = WorkspacePathResolver.GetWorkspaceFolder(project.Id, project.Name);
                PocSnapshots.TryCapture(resolver.GetProjectWorkspacePath(projectKey), resolver.GetMockupPath(projectKey), task.Id);
            }

            // Vòng dựng mới vừa mang các ghi chú hoãn: từ đây chúng đi ĐÚNG đường đóng vòng của một lần sửa
            // POC bên dưới (Sent → quy ước trình bày → Addressed), như thể đã được gửi cho Dev.
            var carriedDeferred = deferredPocComments.Count == 0
                ? 0
                : await scope.ServiceProvider.GetRequiredService<PocDeferredFeedbackService>()
                    .MarkSentAsync(deferredPocComments.Select(c => c.Id).ToList(), task.Id, cancellationToken);

            // Vòng DỰNG MỚI (không phải vòng chỉnh sửa) xong ⇒ ghi chú đã gửi về Requirement trước đó đã đi
            // hết đường của nó: tài liệu đã sửa, bản demo đã dựng lại từ đó. Xem MarkRoutedAppliedAsync.
            if (task.Type == AgentTaskType.PocPreview && task.RevisionFeedback == null)
                await scope.ServiceProvider.GetRequiredService<PocDeferredFeedbackService>()
                    .MarkRoutedAppliedAsync(task.ProjectId, task.Id, task.StartedAt ?? task.CreatedAt, cancellationToken);

            // Vòng CHỈNH SỬA POC (hoặc vòng dựng mới đã mang ghi chú hoãn) vừa xong: các ghi chú ghim đã
            // thật sự dẫn tới một lần sửa, nên chúng thành QUY ƯỚC TRÌNH BÀY của CHÍNH dự án này. (Bài học
            // cho bộ câu hỏi của BA thì KHÔNG rút ở đây nữa — nó đợi tới mốc người dùng DUYỆT bản demo, xem
            // RequirementMemoryHarvester.)
            if (task.Type == AgentTaskType.PocPreview && (task.RevisionFeedback != null || carriedDeferred > 0))
            {
                // Bản vá vừa rồi chỉ nằm trong poc-demo.html, mà vòng dựng POC kế tiếp ghi đè cả file đó
                // về template — không chắt lọc ở đây thì mọi góp ý giao diện người dùng đã chấp nhận mất
                // trắng. Phải chạy TRƯỚC MarkSentPocCommentsAddressedAsync: nó đọc đúng tập ghi chú còn ở
                // trạng thái Sent.
                await scope.ServiceProvider.GetRequiredService<PocUiConventionService>()
                    .TryHarvestAsync(task.ProjectId, task.WorkflowRunId, cancellationToken);

                // Các ghi chú đã đi vào vòng sửa này chuyển sang "đã xử lý" kèm bàn giao của agent. Không
                // có bước này, người review vòng sau nhìn danh sách ghi chú y hệt vòng trước và không có
                // cách nào biết cái nào đã được đụng tới — họ phải rà lại cả bản demo từ đầu.
                await MarkSentPocCommentsAddressedAsync(db, task, cancellationToken);
            }

            // CỔNG BIÊN DỊCH: code vừa sinh phải build được thì mới đi tiếp. Chấm bằng MÁY (app tự chạy
            // dotnet build/npm run build), không phải bằng lời tự khai của agent — xem
            // ImplementationBuildVerifier. Đỏ thì đây là một CHU TRÌNH (Implementation ⇄ BuildFix) như
            // Testing↔BugFix, nên xử lý cùng chỗ và cùng kiểu với nó.
            //
            // Vòng tự sửa lỗi (Testing↔BugFix) là một CHU TRÌNH (không phải hand-off tuyến tính) nên
            // được xử lý riêng. Nếu task này không thuộc chu trình nào thì rơi về cổng duyệt tuyến tính.
            if (!await TryAdvanceBuildGateAsync(gateProgress, scope, db, task, project, repositories, cancellationToken))
                if (!await TryAdvanceTestFixCycleAsync(gateProgress, db, task, notifier, cancellationToken))
                    await AdvanceLinearPipelineAsync(gateProgress, notifier, task, cancellationToken);

            await db.SaveChangesAsync(cancellationToken);
            // Task đã Completed và ĐÃ LƯU ⇒ checkpoint hết việc. Xoá SAU khi lưu: nếu lần lưu trên hỏng,
            // task rơi về Failed và checkpoint còn đó để "Thử lại" chỉ phải xin lại câu trả lời cuối.
            await DropCheckpointAsync(checkpoints, task.Id);
            gateProgress.Flush();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // App shutting down mid-task: leave it Running and let the startup reaper re-queue it on the
            // next launch, instead of recording a misleading Failed for work that was merely interrupted.
            throw;
        }
        catch (Exception ex)
        {
            // Mark Failed in a FRESH scope: the run's DbContext may already be faulted (e.g. the
            // exception was a DbUpdateException), so reusing it to save the failure could itself throw
            // and leave the task stuck non-terminal. Mốc "error" phát SAU khi đã ghi Failed để UI đọc lại
            // status là thấy đúng trạng thái cuối (xem DeferredProgress).
            await MarkTaskFailedAsync(task.Id, ex.Message);
            _progress.Report(task.WorkflowRunId, "error", Loc.T("AgentTaskWorker.ProcessClaimedTaskAsync.17"), ex.Message);
        }
    }

    // Chạy cổng kịch bản nghiệm thu cho một lượt POC vừa xong và trả bàn giao đã nối mục kết quả của cổng.
    // Vòng tự sửa chạy NGAY TRONG task này (không enqueue task mới): nó không phải một bước người duyệt được
    // hỏi tới, không được tiêu lượt "Yêu cầu chỉnh sửa" của người dùng (trần đó đếm task có RevisionFeedback),
    // và bản chụp POC + đóng vòng ghi chú bên dưới phải chạy trên bản demo ĐÃ qua cổng. Vòng sửa giữ đủ tool
    // (như vòng chỉnh sửa): model của lượt mới không nhớ bản demo nên phải đọc được nó. Không checkpoint: sản
    // phẩm nằm trên đĩa, lượt chạy tiếp sau một lần hỏng giữa chừng sẽ chấm lại đúng bản demo đó.
    private async Task<string> EnforcePocUatGateAsync(IServiceScope scope, AgentRunService agentRunService,
        WorkflowTaskPromptBuilder promptBuilder, AgentTask task, string output, string acceptanceBlock,
        string conventionsBlock, CancellationToken cancellationToken)
    {
        var pocTools = scope.ServiceProvider.GetRequiredService<WorkspaceTools>();
        var fixHandoffs = new List<string>();
        void Report(string kind, string message, string? detail) =>
            _progress.Report(task.WorkflowRunId, kind, message, detail);

        var outcome = await PocUatGate.EnforceAsync(
            _ => pocTools.AuditPocForGateAsync(),
            async (_, failures, token) =>
            {
                // Bàn giao lượt trước = bàn giao gốc + các vòng tự sửa đã chạy: vòng 2 phải biết vòng 1 đã thử gì.
                var previous = string.Join(Environment.NewLine + Environment.NewLine,
                    new[] { output }.Concat(fixHandoffs).Where(x => !string.IsNullOrWhiteSpace(x)));
                var prompt = promptBuilder.BuildPocUatFix(task.Input, acceptanceBlock, conventionsBlock, previous,
                    PocUatGate.FormatFailures(failures));
                var fixOutput = await agentRunService.RunAsync(
                    task.ProjectId,
                    task.AgentId!.Value,
                    prompt,
                    DeliveryPipeline.PocUatFixMaxSteps,
                    onProgress: Report,
                    onToken: t => _progress.ReportToken(task.WorkflowRunId, t),
                    workflowRunId: task.WorkflowRunId,
                    cancellationToken: token,
                    // Trần cứng: vòng kế (nếu còn ngạch) được mở với báo cáo audit MỚI — đó mới là "làm tiếp"
                    // đúng nghĩa; kéo dài vòng này tới gấp ba số bước chỉ đốt token trên hướng sửa cũ.
                    overrides: new AgentRunOverrides(AutoContinue: false));
                // Cạn bước giữa vòng sửa không phải lỗi của cả task: bản vá đã ghi xuống đĩa vẫn được chấm lại.
                fixHandoffs.Add(string.Equals(fixOutput, AgentRunService.MaxStepsReachedResult, StringComparison.Ordinal)
                    ? string.Empty
                    : fixOutput);
            },
            DeliveryPipeline.MaxPocUatFixRounds,
            Report,
            cancellationToken);

        var section = PocUatGate.BuildHandoffSection(outcome, fixHandoffs);
        return section == null ? output : output.TrimEnd() + Environment.NewLine + Environment.NewLine + section;
    }

    // Cổng duyệt tuyến tính: bước chạy xong thì DỪNG chờ người duyệt thay vì tự enqueue bước kế.
    // Bước kế chỉ được tạo khi user bấm duyệt (ApproveStageUseCase). CurrentStage giữ nguyên ở bước
    // vừa xong để biết đang chờ duyệt cái gì. Thông báo được Add vào cùng DbContext (không SaveChanges);
    // lần SaveChanges của người gọi lưu chúng atomic với lần chuyển trạng thái. Mốc tiến độ đi qua
    // DeferredProgress vì trạng thái mới chỉ nằm trong DB sau lần SaveChanges đó.
    private static async Task AdvanceLinearPipelineAsync(DeferredProgress progress, INotificationService notifier, AgentTask task, CancellationToken cancellationToken)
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
    private async Task<bool> TryAdvanceBuildGateAsync(DeferredProgress progress, IServiceScope scope, AppDbContext db,
        AgentTask task, Project project, IReadOnlyList<ProjectRepositorySlot> repositories, CancellationToken cancellationToken)
    {
        if (task.Type is not (AgentTaskType.Implementation or AgentTaskType.BuildFix))
            return false;

        var projectKey = WorkspacePathResolver.GetWorkspaceFolder(project.Id, project.Name);
        _progress.Report(task.WorkflowRunId, "build", Loc.T("AgentTaskWorker.TryAdvanceBuildGateAsync"));

        BuildVerificationResult result;
        try
        {
            result = await scope.ServiceProvider.GetRequiredService<ImplementationBuildVerifier>()
                .VerifyAsync(projectKey, repositories,
                    (kind, message, detail) => _progress.Report(task.WorkflowRunId, kind, message, detail),
                    cancellationToken);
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
    private async Task<bool> TryAdvanceTestFixCycleAsync(DeferredProgress progress, AppDbContext db, AgentTask task, INotificationService notifier, CancellationToken cancellationToken)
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

    /// <summary>
    /// Bộ đệm cho các mốc tiến độ báo CHUYỂN TRẠNG THÁI của run ("completed" ở cổng duyệt, "error", …).
    /// UI coi mấy mốc này là tín hiệu để đọc lại <c>/WorkflowStatus</c>; phát chúng TRƯỚC
    /// <c>SaveChangesAsync</c> là một cuộc đua mà trình duyệt thường thua — nó đọc trúng trạng thái CŨ
    /// (Running) trong khi worker chưa lưu xong. Ở cổng duyệt (WaitingForHuman) run KHÔNG terminal nên
    /// SSE không đóng và cũng không còn event nào tới nữa: panel đứng im với badge "Running", banner cổng
    /// không hiện, và thanh "đang gõ" treo mãi ở dòng cuối — đúng triệu chứng "tạo POC xong nhưng chat
    /// treo ở 'Agent đã hoàn tất công việc.'". Gom lại rồi <see cref="Flush"/> sau khi lưu là hết đua.
    /// Chỉ dùng trong luồng xử lý một task (không chia sẻ giữa các thread).
    /// </summary>
    private sealed class DeferredProgress
    {
        private readonly IWorkflowProgressReporter _reporter;
        private readonly Guid _runId;
        private readonly List<(string Kind, string Message, string? Detail)> _pending = new();

        public DeferredProgress(IWorkflowProgressReporter reporter, Guid runId)
        {
            _reporter = reporter;
            _runId = runId;
        }

        public void Report(string kind, string message, string? detail = null)
            => _pending.Add((kind, message, detail));

        /// <summary>Phát các mốc đã gom (gọi NGAY SAU khi trạng thái mới đã được lưu).</summary>
        public void Flush()
        {
            foreach (var (kind, message, detail) in _pending)
                _reporter.Report(_runId, kind, message, detail);

            _pending.Clear();
        }
    }

    // Dọn checkpoint là việc phụ trợ: lỗi ở đây không được biến một task đã xong thành Failed. Dòng mồ côi
    // (nếu có) vô hại — task Completed không bao giờ chạy lại, và nó bị xoá theo task.
    private async Task DropCheckpointAsync(AgentRunCheckpointStore checkpoints, Guid taskId)
    {
        try
        {
            await checkpoints.DeleteAsync(taskId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not delete the checkpoint of agent task {TaskId}.", taskId);
        }
    }

    private static void CompleteRun(WorkflowRun run)
    {
        run.Status = WorkflowRunStatus.Completed;
        run.CurrentStage = WorkflowStageKey.Completed;
        run.FinishedAt = DateTime.UtcNow;
    }

    private static void FailRun(WorkflowRun run)
    {
        run.Status = WorkflowRunStatus.Failed;
        run.CurrentStage = WorkflowStageKey.Failed;
        run.FinishedAt = DateTime.UtcNow;
    }

    // Loads the task in its own scope/DbContext and marks it (and its run) Failed, independent of any
    // faulted context from the failed run. Best-effort: a failure here is logged, not rethrown.
    private async Task MarkTaskFailedAsync(Guid taskId, string error)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var notifier = scope.ServiceProvider.GetRequiredService<INotificationService>();
            var task = await db.AgentTasks.Include(x => x.WorkflowRun).FirstOrDefaultAsync(x => x.Id == taskId);
            if (task == null)
                return;

            task.Status = AgentTaskStatus.Failed;
            task.Error = error;
            task.FinishedAt = DateTime.UtcNow;
            FailRun(task.WorkflowRun);
            await notifier.NotifyRunFailedAsync(task.WorkflowRun, error, CancellationToken.None);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not mark agent task {TaskId} as failed.", taskId);
        }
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

    /// <summary>
    /// Đóng vòng phản hồi cho các ghi chú ghim đã được gửi vào vòng chỉnh sửa POC vừa chạy xong: chuyển
    /// <see cref="PocCommentStatus.Sent"/> → <see cref="PocCommentStatus.Addressed"/> kèm thời điểm và
    /// bàn giao (cắt ngắn) của agent. Người review nhìn là biết cái nào đã được đụng tới, và mở lại đúng
    /// những cái CHƯA đạt cho vòng sau. Best-effort: lỗi ở đây không được làm hỏng task đã hoàn tất.
    /// </summary>
    private static async Task MarkSentPocCommentsAddressedAsync(AppDbContext db, AgentTask task, CancellationToken cancellationToken)
    {
        const int maxNoteChars = 1500;
        try
        {
            var comments = await db.PocComments
                .Where(c => c.ProjectId == task.ProjectId && c.Status == PocCommentStatus.Sent)
                .ToListAsync(cancellationToken);
            if (comments.Count == 0)
                return;

            var note = (task.Output ?? string.Empty).Trim();
            note = TextClip.Ellipsize(note, maxNoteChars);

            foreach (var comment in comments)
            {
                comment.Status = PocCommentStatus.Addressed;
                comment.AddressedAtUtc = DateTime.UtcNow;
                comment.AddressedNote = note.Length == 0 ? null : note;
                // Vòng nào đã xử lý ghi chú này — bằng chứng còn lại khi ghi chú được mở lại ("vẫn chưa đạt")
                // và là ranh giới xoá thật / thu hồi mềm (WasDispatched). RequestStageRevisionUseCase đã nối sẵn cho đường Dispatch; dòng này
                // phủ nốt các ghi chú đi qua nút "Yêu cầu chỉnh sửa" thường ở Agent Dashboard.
                comment.RevisionTaskId ??= task.Id;
            }
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Bước phụ trợ cho trang review — không được làm fail một vòng sửa đã chạy xong.
        }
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

    private async Task EnsureDesignAssetsAsync(IServiceScope scope, AppDbContext db, Guid projectId)
    {
        try
        {
            var project = await db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == projectId);
            if (project == null)
                return;

            var resolver = scope.ServiceProvider.GetRequiredService<WorkspacePathResolver>();
            var projectKey = WorkspacePathResolver.GetWorkspaceFolder(project.Id, project.Name);
            var implDir = Path.GetDirectoryName(resolver.GetMockupPath(projectKey));
            if (string.IsNullOrWhiteSpace(implDir))
                return;

            // Template + bản demo seed sẵn (xem PocDemoSeeder) — cùng một đường với biến thể thử model.
            if (!await PocDemoSeeder.SeedAsync(PocDemoSeeder.TemplatePath(_environment.ContentRootPath), implDir))
                return;

            // POC được dựng LẠI TỪ ĐẦU ⇒ kết quả tự kiểm và các bản chụp của bản cũ không còn để so: giữ
            // lại chỉ khiến vòng audit đầu tiên báo "hồi quy", và trang review liệt kê các vòng thuộc một
            // bản POC không còn tồn tại.
            var workspacePath = resolver.GetProjectWorkspacePath(projectKey);
            PocVerification.Reset(workspacePath);
            PocSnapshots.Reset(workspacePath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not copy POC design assets into the workspace.");
        }
    }
}