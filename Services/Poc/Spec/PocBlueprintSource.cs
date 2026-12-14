using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Requirements.Ux;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Services.Poc.Spec;

/// <summary>
/// Bản thiết kế UX mà bước POC dựng màn hình theo. Ưu tiên ảnh chụp lưu kèm ĐÚNG bản AI Design Spec của lượt
/// chạy (nội dung spec = <c>task.Input</c>): đó là bản đã chèn vào §5/§6c/§6e mà audit đối chiếu, nên demo dựng
/// từ nó không thể lệch chữ của spec. Không tìm thấy (spec sinh trước khi có ảnh chụp) thì lấy ảnh chụp của bản
/// spec mới nhất, rồi mới tới thiết kế sống của project.
/// </summary>
public class PocBlueprintSource
{
    private readonly AppDbContext _db;
    private readonly IProjectArtifactCatalog _artifacts;

    public PocBlueprintSource(AppDbContext db, IProjectArtifactCatalog artifacts)
    {
        _db = db;
        _artifacts = artifacts;
    }

    public async Task<UxBlueprint> LoadAsync(Guid projectId, string? specContent, CancellationToken cancellationToken)
    {
        var fileName = _artifacts.AiDesignSpec.FileName;
        var snapshots = await _db.ProjectDocuments
            .AsNoTracking()
            .Where(d => d.ProjectId == projectId && d.FileName == fileName && d.UxBlueprintSnapshot != null)
            .OrderByDescending(d => d.CreatedAt)
            .Select(d => new { d.Content, d.UxBlueprintSnapshot })
            .ToListAsync(cancellationToken);

        var exact = snapshots.FirstOrDefault(s => specContent != null && string.Equals(s.Content, specContent, StringComparison.Ordinal));
        var json = exact?.UxBlueprintSnapshot ?? snapshots.FirstOrDefault()?.UxBlueprintSnapshot;
        if (json == null)
        {
            var project = await _db.Projects.AsNoTracking()
                .Where(p => p.Id == projectId)
                .Select(p => new { p.UxBlueprint, p.FlowMap })
                .FirstOrDefaultAsync(cancellationToken);
            return project == null ? new UxBlueprint() : UxSpecSections.ForSpec(project.UxBlueprint, project.FlowMap);
        }
        return UxBlueprintBuilder.Parse(json);
    }
}
