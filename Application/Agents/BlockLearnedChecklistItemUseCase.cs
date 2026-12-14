using ICOGenerator.Data;
using ICOGenerator.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.Agents;

/// <summary>
/// Chặn một mục KHÔNG đang dùng (đang chờ, đang nghỉ, đã gộp): chuyển sang "người dùng tắt", tức vào
/// danh sách cấm của mọi vòng harvest sau. Ô tick không làm được việc này — bỏ tick một mục vốn đã không
/// tick thì không đổi gì (xem <see cref="SaveLearnedChecklistUseCase"/>).
/// </summary>
public class BlockLearnedChecklistItemUseCase
{
    private readonly AppDbContext _db;

    public BlockLearnedChecklistItemUseCase(AppDbContext db) => _db = db;

    public async Task<SaveLearnedChecklistResult> ExecuteAsync(AgentRoleKey role, Guid itemId, CancellationToken cancellationToken = default)
    {
        var item = await _db.AgentChecklistItems
            .FirstOrDefaultAsync(x => x.Id == itemId && x.Agent.RoleKey == role, cancellationToken);
        if (item != null && item.Status != ChecklistItemStatus.DisabledByUser)
        {
            item.Status = ChecklistItemStatus.DisabledByUser;
            item.MergedIntoId = null;
            item.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(cancellationToken);
        }

        return SaveLearnedChecklistResult.Ok;
    }
}
