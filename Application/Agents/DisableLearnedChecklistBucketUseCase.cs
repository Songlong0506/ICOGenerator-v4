using ICOGenerator.Data;
using ICOGenerator.Domain.Enums;

namespace ICOGenerator.Application.Agents;

/// <summary>Tắt mọi bài học của một bucket — vai đó thôi áp dụng cả nhóm, nhưng vẫn xem lại/bật lại được.</summary>
public class DisableLearnedChecklistBucketUseCase
{
    private readonly AppDbContext _db;

    public DisableLearnedChecklistBucketUseCase(AppDbContext db) => _db = db;

    public async Task<SaveLearnedChecklistResult> ExecuteAsync(AgentRoleKey role, string? departmentCode, CancellationToken cancellationToken = default)
    {
        var items = await LearnedChecklistBucketLoader.LoadAsync(_db, role, departmentCode, cancellationToken);
        if (items == null)
            return SaveLearnedChecklistResult.AgentNotConfigured;

        foreach (var item in items.Where(x => x.Status == ChecklistItemStatus.Active))
        {
            item.Status = ChecklistItemStatus.DisabledByUser;
            item.UpdatedAt = DateTime.UtcNow;
        }

        await _db.SaveChangesAsync(cancellationToken);
        return SaveLearnedChecklistResult.Ok;
    }
}
