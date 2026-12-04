using ICOGenerator.Data;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.DebugInspection;

/// <summary>
/// Debug MCP: nội dung một <c>ProjectDocument</c> (Product Brief, BRD/SRS/FSD, AI Design Spec…) — bản hiện
/// hành hoặc một revision cũ — kèm danh sách revision để client so sánh các lần ghi đè.
/// </summary>
public class GetDebugDocumentQuery
{
    private readonly AppDbContext _db;

    public GetDebugDocumentQuery(AppDbContext db) => _db = db;

    /// <param name="revision">null = nội dung hiện hành; số = nội dung của revision đó.</param>
    /// <returns>null khi không có tài liệu, hoặc có tài liệu nhưng không có revision được hỏi.</returns>
    public async Task<DebugDocument?> ExecuteAsync(
        Guid documentId, int? revision, int offset, int maxChars, CancellationToken cancellationToken = default)
    {
        var doc = await _db.ProjectDocuments.AsNoTracking()
            .Where(d => d.Id == documentId)
            .Select(d => new { d.Id, d.ProjectId, d.Folder, d.VersionName, d.FileName, d.FilePath, d.CreatedAt, d.Content })
            .FirstOrDefaultAsync(cancellationToken);
        if (doc == null)
            return null;

        var revisions = await _db.ProjectDocumentRevisions.AsNoTracking()
            .Where(r => r.ProjectDocumentId == documentId)
            .OrderBy(r => r.RevisionNumber)
            .Select(r => new DebugDocumentRevision(r.RevisionNumber, r.VersionName, r.ChangeNote, r.Content.Length, r.CreatedAt))
            .ToListAsync(cancellationToken);

        string content;
        if (revision is { } number)
        {
            var stored = await _db.ProjectDocumentRevisions.AsNoTracking()
                .Where(r => r.ProjectDocumentId == documentId && r.RevisionNumber == number)
                .Select(r => r.Content)
                .FirstOrDefaultAsync(cancellationToken);
            if (stored == null)
                return null;
            content = stored;
        }
        else
        {
            content = doc.Content;
        }

        return new DebugDocument(
            doc.Id, doc.ProjectId, doc.Folder, doc.VersionName, doc.FileName, doc.FilePath, doc.CreatedAt,
            revision, revisions, DebugTextWindow.Create(content, offset, maxChars));
    }
}

public sealed record DebugDocument(
    Guid Id,
    Guid ProjectId,
    string Folder,
    string VersionName,
    string FileName,
    string? FilePath,
    DateTime CreatedAt,
    int? Revision,
    IReadOnlyList<DebugDocumentRevision> Revisions,
    DebugTextWindow Content);

public sealed record DebugDocumentRevision(int Number, string VersionName, string ChangeNote, int Chars, DateTime CreatedAt);
