using ICOGenerator.Data;
using ICOGenerator.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.Agents;

/// <summary>Xóa hẳn một mục. Lưu ý: mục biến mất khỏi danh sách cấm nên vòng harvest sau CÓ THỂ học lại.</summary>
public class DeleteLearnedChecklistItemUseCase
{
    private readonly AppDbContext _db;

    public DeleteLearnedChecklistItemUseCase(AppDbContext db) => _db = db;

    public async Task<SaveLearnedChecklistResult> ExecuteAsync(AgentRoleKey role, Guid itemId, CancellationToken cancellationToken = default)
    {
        // Rào vai vào chính câu lệnh xóa: id đi qua form nên một id của vai KHÁC không được phép xóa từ
        // trang của vai này, dù người bấm có đủ quyền AgentsManage.
        var item = await _db.AgentChecklistItems
            .FirstOrDefaultAsync(x => x.Id == itemId && x.Agent.RoleKey == role, cancellationToken);
        if (item != null)
        {
            _db.AgentChecklistItems.Remove(item);
            await _db.SaveChangesAsync(cancellationToken);
        }

        return SaveLearnedChecklistResult.Ok;
    }
}
