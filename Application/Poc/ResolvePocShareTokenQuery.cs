using ICOGenerator.Data;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.Poc;

/// <summary>
/// Đổi token trong URL của khách thành project được phép xem (kèm tên người nhận link). Trả <c>null</c> cho MỌI trường hợp không
/// hợp lệ (token lạ, hết hạn, đã thu hồi) — người lạ không phân biệt được "token sai" với "token đã hết
/// hạn", nên không dò được token nào từng tồn tại.
/// </summary>
public class ResolvePocShareTokenQuery
{
    private readonly AppDbContext _db;

    public ResolvePocShareTokenQuery(AppDbContext db)
    {
        _db = db;
    }

    public async Task<PocShareAccess?> ExecuteAsync(string? token, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 64)
            return null;

        var link = await _db.PocShareLinks.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Token == token, cancellationToken);

        return link != null && link.IsUsable(DateTime.UtcNow)
            ? new PocShareAccess(link.ProjectId, string.IsNullOrWhiteSpace(link.Label) ? null : link.Label.Trim(), link.Id)
            : null;
    }
}
