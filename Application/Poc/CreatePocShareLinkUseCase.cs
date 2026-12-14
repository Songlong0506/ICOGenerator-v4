using System.Security.Cryptography;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.Poc;

/// <summary>
/// Tạo link chia sẻ bản demo cho người KHÔNG có tài khoản. Hạn dùng là bắt buộc và bị kẹp trần: một
/// link "sống mãi" là thứ không ai nhớ để thu hồi.
///
/// <para>
/// Người nhận ("Send to", lưu ở <see cref="PocShareLink.Label"/>) cũng bắt buộc: mỗi link là của MỘT
/// người, nên mọi góp ý gửi qua link đó được đứng tên người ấy — khách khỏi phải gõ tên mình ở mỗi lần
/// Add Note (xem <see cref="ResolvePocShareTokenQuery"/>).
/// </para>
/// </summary>
public class CreatePocShareLinkUseCase
{
    public const int DefaultDays = 14;
    public const int MaxDays = 90;

    /// <summary>Trần số link CÒN HIỆU LỰC mỗi project — đủ cho một buổi nghiệm thu, chặn việc rải link vô tội vạ.</summary>
    private const int MaxActiveLinks = 10;

    private readonly AppDbContext _db;

    public CreatePocShareLinkUseCase(AppDbContext db)
    {
        _db = db;
    }

    public async Task<(CreatePocShareLinkResult Result, PocShareLinkItem? Item)> ExecuteAsync(
        Guid projectId, string? label, int days, string? createdBy, CancellationToken cancellationToken = default)
    {
        label = label?.Trim();
        if (string.IsNullOrEmpty(label))
            return (CreatePocShareLinkResult.MissingRecipient, null);

        if (!await _db.Projects.AnyAsync(p => p.Id == projectId, cancellationToken))
            return (CreatePocShareLinkResult.ProjectNotFound, null);

        var now = DateTime.UtcNow;
        var activeCount = await _db.PocShareLinks
            .CountAsync(x => x.ProjectId == projectId && x.RevokedAtUtc == null && x.ExpiresAtUtc > now, cancellationToken);
        if (activeCount >= MaxActiveLinks)
            return (CreatePocShareLinkResult.TooManyLinks, null);

        var link = new PocShareLink
        {
            ProjectId = projectId,
            Token = GenerateToken(),
            Label = label[..Math.Min(label.Length, 200)],
            CreatedByUsername = createdBy,
            ExpiresAtUtc = now.AddDays(Math.Clamp(days <= 0 ? DefaultDays : days, 1, MaxDays))
        };

        _db.PocShareLinks.Add(link);
        await _db.SaveChangesAsync(cancellationToken);

        return (CreatePocShareLinkResult.Ok,
            new PocShareLinkItem(link.Id, link.Token, link.Label, link.ExpiresAtUtc, null, link.CreatedByUsername, link.CreatedAt));
    }

    // 32 byte entropy, base64url (không có ký tự cần escape trong URL). Đoán được token là vào được bản
    // demo, nên nguồn ngẫu nhiên phải là loại mật mã, không phải Random.
    private static string GenerateToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace("+", "-").Replace("/", "_").TrimEnd('=');
}
