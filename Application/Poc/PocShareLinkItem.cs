namespace ICOGenerator.Application.Poc;

/// <summary>Một link chia sẻ ở dạng trang quản lý hiển thị được (token đi kèm để dựng URL đầy đủ).</summary>
public record PocShareLinkItem(Guid Id, string Token, string? Label, DateTime ExpiresAtUtc, DateTime? RevokedAtUtc, string? CreatedBy, DateTime CreatedAt)
{
    public bool IsUsable => RevokedAtUtc == null && ExpiresAtUtc > DateTime.UtcNow;
}
