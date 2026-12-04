using ICOGenerator.Data;
using ICOGenerator.Services.Artifacts;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.DebugInspection;

/// <summary>Debug MCP: tìm dự án theo tên (chuỗi con), mới nhất trước — để client lấy <c>projectId</c>.</summary>
public class ListDebugProjectsQuery
{
    private const int MaxTake = 100;
    private readonly AppDbContext _db;

    public ListDebugProjectsQuery(AppDbContext db) => _db = db;

    public async Task<IReadOnlyList<DebugProjectListItem>> ExecuteAsync(
        string? search, int take, CancellationToken cancellationToken = default)
    {
        take = Math.Clamp(take, 1, MaxTake);
        var query = _db.Projects.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(p => p.Name.Contains(term) || p.Description.Contains(term));
        }

        var rows = await query
            .OrderByDescending(p => p.CreatedAt)
            .Take(take)
            .Select(p => new { p.Id, p.Name, p.CreatedAt, p.CreatedByUsername, p.OrgUnitCode })
            .ToListAsync(cancellationToken);

        return rows
            .Select(p => new DebugProjectListItem(
                p.Id, p.Name, p.CreatedAt, p.CreatedByUsername, p.OrgUnitCode,
                WorkspacePathResolver.GetWorkspaceFolder(p.Id, p.Name)))
            .ToList();
    }
}

public sealed record DebugProjectListItem(
    Guid Id, string Name, DateTime CreatedAt, string? CreatedBy, string? OrgUnitCode, string WorkspaceFolder);
