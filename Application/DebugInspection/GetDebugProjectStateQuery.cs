using ICOGenerator.Data;
using ICOGenerator.Domain;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.DebugInspection;

/// <summary>
/// Debug MCP: đọc một cột trạng thái nội bộ lớn của <see cref="Project"/> (tóm tắt hội thoại, bản đồ bao
/// phủ, bản thiết kế UX…) — chính là "trí nhớ" mà BA/pipeline dựa vào, thường là chỗ cần soi khi kết quả lạ.
/// Chỉ những cột trong <see cref="Fields"/> mới đọc được: danh sách trắng, để cột bí mật thêm vào sau này
/// (như <c>GitAccessToken</c>) không bao giờ lọt ra chỉ vì có tên.
/// </summary>
public class GetDebugProjectStateQuery
{
    public static readonly IReadOnlyDictionary<string, Func<Project, string?>> Fields =
        new Dictionary<string, Func<Project, string?>>(StringComparer.OrdinalIgnoreCase)
        {
            [nameof(Project.ConversationSummary)] = p => p.ConversationSummary,
            [nameof(Project.RequirementCoverageMap)] = p => p.RequirementCoverageMap,
            [nameof(Project.OpenQuestions)] = p => p.OpenQuestions,
            [nameof(Project.CoverageUndoSnapshot)] = p => p.CoverageUndoSnapshot,
            [nameof(Project.PermissionMatrix)] = p => p.PermissionMatrix,
            [nameof(Project.FlowMap)] = p => p.FlowMap,
            [nameof(Project.UxBlueprint)] = p => p.UxBlueprint,
            [nameof(Project.ReportMap)] = p => p.ReportMap,
            [nameof(Project.PendingChecklistHarvestVersion)] = p => p.PendingChecklistHarvestVersion,
        };

    private readonly AppDbContext _db;

    public GetDebugProjectStateQuery(AppDbContext db) => _db = db;

    /// <returns>null khi không có dự án hoặc tên cột không nằm trong <see cref="Fields"/>.</returns>
    public async Task<DebugTextWindow?> ExecuteAsync(
        Guid projectId, string field, int offset, int maxChars, CancellationToken cancellationToken = default)
    {
        if (!Fields.TryGetValue(field ?? string.Empty, out var read))
            return null;

        var project = await _db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == projectId, cancellationToken);
        return project == null ? null : DebugTextWindow.Create(read(project), offset, maxChars);
    }
}
