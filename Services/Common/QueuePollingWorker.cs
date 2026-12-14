namespace ICOGenerator.Services.Common;

/// <summary>
/// Khung chung của các worker nền nhặt việc từ một hàng đợi trong DB (<c>AgentTaskWorker</c>,
/// <c>EvalRunWorker</c>, <c>PocVariantWorker</c>): một lần dọn việc mồ côi lúc khởi động, rồi lặp — chạy
/// từng bước poll, nghỉ <see cref="PollInterval"/>, lặp lại — cho tới khi app dừng.
///
/// <para>
/// Luật lỗi là thứ lớp này giữ cho cả ba, và trước đây mỗi worker chép lại một bản:
/// <list type="bullet">
/// <item>Lỗi của MỘT bước poll chỉ được log — vòng lặp vẫn sống, bước kế và vòng kế vẫn chạy. Mỗi bước bọc
/// lỗi RIÊNG, nên một loại việc lỗi không chặn loại việc kia trong cùng worker.</item>
/// <item>Cancellation do app dừng KHÔNG thoát khỏi <c>ExecuteAsync</c> (host coi đó là crash) — vòng lặp
/// kết thúc sạch.</item>
/// <item>Lỗi lúc dọn mồ côi chỉ được log; worker vẫn vào vòng poll.</item>
/// </list>
/// </para>
/// </summary>
public abstract class QueuePollingWorker : BackgroundService
{
    private readonly ILogger _logger;

    protected QueuePollingWorker(ILogger logger)
    {
        _logger = logger;
    }

    /// <summary>Khoảng nghỉ giữa hai vòng poll.</summary>
    protected abstract TimeSpan PollInterval { get; }

    /// <summary>Các bước của MỘT vòng poll, chạy theo thứ tự; mỗi bước bọc lỗi riêng.</summary>
    protected abstract IReadOnlyList<PollStep> PollSteps { get; }

    /// <summary>Dọn việc mồ côi (còn Running sau một lần restart) — chạy MỘT lần trước vòng poll.</summary>
    protected virtual Task RecoverOrphanedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Câu log khi <see cref="RecoverOrphanedAsync"/> lỗi.</summary>
    protected virtual string RecoverFailureMessage => "Failed to recover orphaned work at startup.";

    /// <summary>Chạy sau khi vòng poll dừng (app shutdown) — vd chờ các việc đang bay unwind. Không được ném.</summary>
    protected virtual Task OnStoppedAsync() => Task.CompletedTask;

    protected sealed override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RecoverOrphanedAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{Failure}", RecoverFailureMessage);
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            foreach (var step in PollSteps)
            {
                try
                {
                    await step.RunAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "{Failure}", step.FailureMessage);
                }
            }

            // Nuốt cancellation của shutdown tại đây thay vì để nó thoát khỏi ExecuteAsync (host coi đó là
            // crash) — shutdown thành một lần thoát sạch.
            try
            {
                await Task.Delay(PollInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        await OnStoppedAsync();
    }
}

/// <summary>Một bước của vòng poll và câu log khi nó lỗi.</summary>
public sealed record PollStep(Func<CancellationToken, Task> RunAsync, string FailureMessage);
