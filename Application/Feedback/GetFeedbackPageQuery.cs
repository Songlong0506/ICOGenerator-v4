using ICOGenerator.Data;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Feedback;
using ICOGenerator.Services.Identity;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.Feedback;

/// <summary>
/// Dựng dữ liệu màn hình Feedback. Người có quyền <see cref="AppPermission.FeedbackManage"/> thấy TOÀN BỘ
/// phản hồi; người dùng thường chỉ thấy phản hồi của chính mình (theo username). Hỗ trợ lọc theo trạng thái
/// và loại. Trả kèm giới hạn upload để view hiển thị/hint.
/// </summary>
public class GetFeedbackPageQuery
{
    private readonly AppDbContext _db;
    private readonly UserDisplayNameResolver _displayNames;

    public GetFeedbackPageQuery(AppDbContext db, UserDisplayNameResolver displayNames)
    {
        _db = db;
        _displayNames = displayNames;
    }

    public async Task<FeedbackPage> ExecuteAsync(
        string? username, bool canManage, FeedbackStatus? statusFilter, FeedbackType? typeFilter,
        CancellationToken cancellationToken = default)
    {
        var query = _db.Feedbacks
            .AsNoTracking()
            .Include(f => f.Attachments)
            .AsQueryable();

        // Người dùng thường: chỉ phản hồi của mình. Không có username (hiếm) ⇒ không thấy gì.
        if (!canManage)
            query = query.Where(f => f.CreatedByUsername != null && f.CreatedByUsername == username);

        if (statusFilter.HasValue)
            query = query.Where(f => f.Status == statusFilter.Value);
        if (typeFilter.HasValue)
            query = query.Where(f => f.Type == typeFilter.Value);

        var rows = await query
            .OrderByDescending(f => f.CreatedAt)
            .ToListAsync(cancellationToken);

        // Cột "Submitted by" hiện tên người (AppUser.DisplayName) thay vì mã đăng nhập. SubmittedByName
        // lưu lúc gửi có thể chỉ là username, nên tra theo CreatedByUsername trước; không tra được thì
        // fallback SubmittedByName rồi tới username.
        var names = await _displayNames.ResolveManyAsync(rows.Select(f => f.CreatedByUsername), cancellationToken);

        var items = rows.Select(f => new FeedbackListItem(
            f.Id,
            f.Type,
            f.Status,
            f.Title,
            f.Message,
            SubmitterName(names, f.CreatedByUsername, f.SubmittedByName),
            f.CreatedAt,
            username != null && f.CreatedByUsername == username,
            f.Attachments
                .OrderBy(a => a.CreatedAt)
                .Select(a => new FeedbackAttachmentVm(a.Id, a.FileName, a.Kind, a.SizeBytes))
                .ToList()))
            .ToList();

        return new FeedbackPage(
            items,
            canManage,
            statusFilter,
            typeFilter,
            FeedbackAttachmentStore.MaxFileBytes,
            FeedbackAttachmentStore.MaxFiles,
            FeedbackAttachmentStore.AllowedExtensionList.OrderBy(x => x).ToList());
    }

    private static string SubmitterName(
        IReadOnlyDictionary<string, string> names, string? username, string? submittedByName)
    {
        if (!string.IsNullOrWhiteSpace(username) && names.TryGetValue(username.Trim(), out var displayName))
            return displayName;
        if (!string.IsNullOrWhiteSpace(submittedByName))
            return submittedByName;
        return string.IsNullOrWhiteSpace(username) ? "—" : username;
    }
}
