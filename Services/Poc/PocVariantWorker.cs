using ICOGenerator.Localization;
using ICOGenerator.Data;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Common;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Services.Poc;

/// <summary>
/// BackgroundService chạy các biến thể POC thử model ở trạng thái Queued (cùng mẫu poll như
/// <c>EvalRunWorker</c>). Tách khỏi <see cref="AgentTaskWorker"/> có chủ ý: worker đó là động cơ của
/// pipeline — mọi task nó nhặt đều dẫn tới cổng duyệt/bước kế — còn một lượt thử không thuộc run nào.
///
/// <para>
/// Chạy TUẦN TỰ, mỗi lần một biến thể trên toàn hệ thống: một lượt dựng POC là hàng chục lời gọi model
/// trả tiền thật, và <see cref="PocVariantRunner"/> chốt chi phí theo khung giờ chạy nên hai lượt chồng
/// nhau sẽ cộng lẫn tiền của nhau. Lúc khởi động, lượt còn Running là mồ côi sau restart ⇒ Failed (không
/// resume giữa chừng; thử lại là bấm lại).
/// </para>
/// </summary>
public class PocVariantWorker : QueuePollingWorker
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<PocVariantWorker> _logger;

    public PocVariantWorker(IServiceScopeFactory scopeFactory, ILogger<PocVariantWorker> logger)
        : base(logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override TimeSpan PollInterval => TimeSpan.FromSeconds(3);

    protected override IReadOnlyList<PollStep> PollSteps =>
        [new(ProcessNextAsync, "Failed while processing queued POC variants.")];

    protected override string RecoverFailureMessage => "Failed to recover orphaned POC variants at startup.";

    private async Task ProcessNextAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var nextId = await db.PocVariants
            .Where(x => x.Status == PocVariantStatus.Queued)
            .OrderBy(x => x.CreatedAt)
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (nextId is not Guid id)
            return;

        try
        {
            await scope.ServiceProvider.GetRequiredService<PocVariantRunner>().RunAsync(id, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Runner tự ghi Failed cho lỗi của lượt chạy; tới đây là lỗi hạ tầng (DB…) — vẫn phải đánh dấu,
            // nếu không UI treo "Đang chạy" và hàng đợi nhặt lại đúng dòng này mãi.
            _logger.LogError(ex, "POC variant {VariantId} failed unexpectedly.", id);
            await MarkFailedAsync(id, ex.Message, cancellationToken);
        }
    }

    private async Task MarkFailedAsync(Guid id, string error, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var variant = await db.PocVariants.FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
            if (variant == null || variant.Status is PocVariantStatus.Completed or PocVariantStatus.Failed)
                return;

            variant.Status = PocVariantStatus.Failed;
            variant.Error = error;
            variant.FinishedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            scope.ServiceProvider.GetRequiredService<PocVariantProgress>().Clear(id);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not mark POC variant {VariantId} as failed.", id);
        }
    }

    protected override async Task RecoverOrphanedAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var orphaned = await db.PocVariants.Where(x => x.Status == PocVariantStatus.Running).ToListAsync(cancellationToken);
        if (orphaned.Count == 0)
            return;

        var now = DateTime.UtcNow;
        foreach (var variant in orphaned)
        {
            variant.Status = PocVariantStatus.Failed;
            variant.Error = Loc.T("PocVariantWorker.RecoverOrphanedAsync");
            variant.FinishedAt = now;
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
