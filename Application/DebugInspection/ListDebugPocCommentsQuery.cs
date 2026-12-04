using ICOGenerator.Data;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.DebugInspection;

/// <summary>Debug MCP: mọi ghi chú review (POC lẫn Product Brief) của dự án, kể cả đã thu hồi — theo thời gian.</summary>
public class ListDebugPocCommentsQuery
{
    private const int NoteChars = 1_500;
    private readonly AppDbContext _db;

    public ListDebugPocCommentsQuery(AppDbContext db) => _db = db;

    public async Task<IReadOnlyList<DebugPocComment>> ExecuteAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        var rows = await _db.PocComments.AsNoTracking()
            .Where(c => c.ProjectId == projectId)
            .OrderBy(c => c.CreatedAt)
            .ToListAsync(cancellationToken);

        return rows.Select(c => new DebugPocComment(
                c.Id, c.CreatedAt, c.Target.ToString(), c.BriefVersion, c.Status.ToString(), c.Route?.ToString(),
                c.PageView, c.ElementLabel, c.ElementPath, c.Quote, c.Comment, c.CreatedByUsername,
                c.PocShareLinkId != null, c.AddressedAtUtc, DebugTextWindow.Preview(c.AddressedNote, NoteChars),
                c.RevisionTaskId, c.WithdrawnAtUtc))
            .ToList();
    }
}

public sealed record DebugPocComment(
    Guid Id,
    DateTime CreatedAt,
    string Target,
    string BriefVersion,
    string Status,
    string? Route,
    string PageView,
    string ElementLabel,
    string ElementPath,
    string? Quote,
    string Comment,
    string? CreatedBy,
    bool FromGuestLink,
    DateTime? AddressedAtUtc,
    string AddressedNote,
    Guid? RevisionTaskId,
    DateTime? WithdrawnAtUtc);
