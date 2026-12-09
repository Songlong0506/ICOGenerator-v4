using ICOGenerator.Localization;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Services.Requirements;

/// <summary>
/// Tra cứu agent BA (RoleKey = BusinessAnalyst) kèm model — một chỗ duy nhất cho mọi use case requirement,
/// thay vì mỗi service tự query rồi tự xử lý thiếu cấu hình mỗi kiểu một chút.
/// </summary>
public class BAAgentResolver
{
    private readonly AppDbContext _db;

    public BAAgentResolver(AppDbContext db)
    {
        _db = db;
    }

    /// <summary>
    /// Các agent BA theo thứ tự ỔN ĐỊNH. Hiện <c>Agent.RoleKey</c> có unique index nên DB có tối đa một agent BA;
    /// thứ tự giữ lại làm chốt phòng thủ: nếu index đó bị gỡ, "First" trên truy vấn KHÔNG có ORDER BY là thứ tự
    /// do SQL Server tùy ý chọn, mỗi lời gọi có thể rơi vào một agent khác — tức một MODEL, một ENDPOINT khác.
    /// Mọi chỗ cần agent BA đều đi qua class này để luôn nhìn thấy cùng một agent.
    /// </summary>
    private IQueryable<Agent> OrderedBaAgents() =>
        _db.Agents
            .Where(x => x.RoleKey == AgentRoleKey.BusinessAnalyst)
            .OrderBy(x => x.CreatedAt)
            .ThenBy(x => x.Id);

    /// <summary>
    /// Id agent BA để GẮN vào task (không cần model — task chưa chạy, worker tự báo lỗi cấu hình lúc chạy);
    /// null khi chưa có agent BA nào.
    /// </summary>
    public Task<Guid?> FindIdAsync(CancellationToken cancellationToken = default) =>
        OrderedBaAgents()
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);

    /// <summary>
    /// Bản "mềm" cho luồng chat: trả null khi chưa cấu hình BA agent HOẶC agent chưa gắn model. Thiếu
    /// cấu hình là chuyện vận hành, không phải crash bất thường — caller trả status để UI hiện thông báo
    /// thân thiện thay vì 500. Agent trả về luôn có <see cref="Agent.AiModel"/> khác null.
    /// </summary>
    public async Task<Agent?> FindConfiguredAsync(CancellationToken cancellationToken = default)
    {
        var ba = await OrderedBaAgents()
            .Include(x => x.AiModel)
            .FirstOrDefaultAsync(cancellationToken);
        return ba?.AiModel == null ? null : ba;
    }

    /// <summary>
    /// Bản "cứng" cho các bước sinh tài liệu (chạy trong workflow): thiếu cấu hình thì throw với thông
    /// điệp hướng dẫn để task fail rõ ràng, thay vì chạy tiếp với agent rỗng.
    /// </summary>
    public async Task<Agent> GetRequiredAsync(CancellationToken cancellationToken = default)
    {
        var ba = await OrderedBaAgents()
            .Include(x => x.AiModel)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException(
                Loc.T("BAAgentResolver.GetRequiredAsync"));

        if (ba.AiModel == null)
            throw new InvalidOperationException("BA agent model is not configured.");

        return ba;
    }
}
