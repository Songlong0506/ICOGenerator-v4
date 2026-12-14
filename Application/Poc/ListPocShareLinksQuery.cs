using ICOGenerator.Data;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.Poc;

/// <summary>Danh sách link chia sẻ của một project (mới nhất trước) cho panel quản lý ở trang POC Review.</summary>
public class ListPocShareLinksQuery
{
    private readonly AppDbContext _db;

    public ListPocShareLinksQuery(AppDbContext db)
    {
        _db = db;
    }

    public async Task<List<PocShareLinkItem>> ExecuteAsync(Guid projectId, CancellationToken cancellationToken = default) =>
        await _db.PocShareLinks.AsNoTracking()
            .Where(x => x.ProjectId == projectId)
            .OrderByDescending(x => x.CreatedAt)
            .Select(x => new PocShareLinkItem(x.Id, x.Token, x.Label, x.ExpiresAtUtc, x.RevokedAtUtc, x.CreatedByUsername, x.CreatedAt))
            .ToListAsync(cancellationToken);
}
