using ICOGenerator.Localization;
using System.Collections.Concurrent;
using ICOGenerator.Data;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Domain;
using ICOGenerator.Services.Common;
using ICOGenerator.Services.Notifications;
using Microsoft.EntityFrameworkCore;
using ICOGenerator.Services.Learning;
using ICOGenerator.Services.Workflows.TaskHandlers;

namespace ICOGenerator.Services.Workflows;

public class AgentTaskWorker : QueuePollingWorker
{
    // Trần cứng cho Workers:MaxConcurrentAgentTasks — mỗi task là một agent run dài (nhiều lời gọi
    // LLM), chạy quá nhiều task song song chỉ dồn nghẽn về endpoint model.
    private const int MaxConfigurableConcurrency = 16;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<AgentTaskWorker> _logger;
    private readonly IWorkflowProgressReporter _progress;
    private readonly int _maxConcurrentTasks;

    // Task đang bay (taskId → Task xử lý) và project đang bận. Dispatcher (vòng ExecuteAsync) là người
    // ghi/dọn duy nhất của _inFlight; _busyProjects được chính task xử lý gỡ trong finally khi xong —
    // ConcurrentDictionary vì hai việc đó xảy ra trên thread khác nhau.
    private readonly ConcurrentDictionary<Guid, Task> _inFlight = new();
    private readonly ConcurrentDictionary<Guid, byte> _busyProjects = new();

    public AgentTaskWorker(IServiceScopeFactory scopeFactory, ILogger<AgentTaskWorker> logger, IWorkflowProgressReporter progress, IConfiguration configuration)
        : base(logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _progress = progress;
        // Mặc định 1 = giữ nguyên hành vi tuần tự cũ (an toàn cho LLM tự host một model). Tăng lên khi
        // endpoint model chịu được nhiều request song song để các PROJECT khác nhau không phải xếp hàng
        // chờ nhau cả một bước Implementation dài — trong MỘT project task vẫn luôn chạy tuần tự.
        _maxConcurrentTasks = Math.Clamp(configuration.GetValue("Workers:MaxConcurrentAgentTasks", 1), 1, MaxConfigurableConcurrency);
    }

    protected override TimeSpan PollInterval => TimeSpan.FromSeconds(2);

    protected override IReadOnlyList<PollStep> PollSteps =>
        [new(DispatchQueuedTasksAsync, "Failed while dispatching queued workflow agent tasks.")];

    // Không có bước dọn mồ côi ở đây: task còn Running sau restart do reaper của DbInitializer re-queue.

    // Shutdown: chờ các task đang bay unwind (chúng quan sát stoppingToken nên dừng nhanh). Task bị
    // ngắt giữa chừng để nguyên Running — reaper của DbInitializer re-queue ở lần khởi động sau,
    // đúng ngữ nghĩa cũ khi worker tuần tự bị ngắt.
    protected override async Task OnStoppedAsync()
    {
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
            DeliveryPipelineAdvancer.FailRun(task.WorkflowRun);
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

            // Phần việc riêng của từng loại task nằm ở TaskHandlers/ (keyed theo AgentTaskType, xem
            // AddWorkflowServices); loại chưa có handler riêng đi đường chung: một lượt agent theo prompt của bước.
            var handler = scope.ServiceProvider.GetKeyedService<IAgentTaskHandler>(task.Type)
                          ?? scope.ServiceProvider.GetRequiredService<AgentRunTaskHandler>();
            await handler.HandleAsync(new AgentTaskContext(scope, db, task, notifier, gateProgress), cancellationToken);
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
            DeliveryPipelineAdvancer.FailRun(task.WorkflowRun);
            await notifier.NotifyRunFailedAsync(task.WorkflowRun, error, CancellationToken.None);
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not mark agent task {TaskId} as failed.", taskId);
        }
    }
}