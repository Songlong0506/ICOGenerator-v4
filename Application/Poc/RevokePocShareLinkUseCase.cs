using ICOGenerator.Data;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.Poc;

/// <summary>Thu hồi một link chia sẻ (không xóa để còn dấu vết ai đã tạo link nào).</summary>
public class RevokePocShareLinkUseCase
{
    private readonly AppDbContext _db;

    public RevokePocShareLinkUseCase(AppDbContext db)
    {
        _db = db;
    }

    /// <param name="projectId">Project mà caller ĐÃ kiểm quyền — link phải thuộc đúng project này.</param>
    public async Task<bool> ExecuteAsync(Guid projectId, Guid linkId, CancellationToken cancellationToken = default)
    {
        var link = await _db.PocShareLinks.FirstOrDefaultAsync(x => x.Id == linkId && x.ProjectId == projectId, cancellationToken);
        if (link == null)
            return false;

        link.RevokedAtUtc ??= DateTime.UtcNow;
        await _db.SaveChangesAsync(cancellationToken);
        return true;
    }
}
