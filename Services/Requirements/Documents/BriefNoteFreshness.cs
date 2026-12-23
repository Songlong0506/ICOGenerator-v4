using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Services.Requirements.Documents;

/// <summary>
/// Bản nháp Product Brief có đang CŨ hơn ghi chú người dùng đã gửi không.
/// <para>
/// Gửi ghi chú xong thì BA có thể HỎI LẠI trong khung chat thay vì soạn ngay; bản nháp cũ vẫn nằm đó với nút Approve
/// sáng nguyên. Người dùng duyệt nhầm là spec và bản demo dựng từ bản chưa sửa, còn ghi chú thì mang nhãn "đã đưa vào
/// V1" dù không bản nào chứa nó.
/// </para>
/// </summary>
public static class BriefNoteFreshness
{
    /// <summary>Có ghi chú trên bản nháp mà chưa lượt soạn nào chạy XONG sau khi nó được gửi.</summary>
    public static async Task<bool> HasPendingNotesAsync(AppDbContext db, Guid projectId, CancellationToken cancellationToken = default)
    {
        var latestNote = await db.PocComments.AsNoTracking()
            .Where(c => c.ProjectId == projectId && c.Target == PocCommentTarget.Brief
                        && c.BriefVersion == BriefVersionResolver.DraftVersion && c.WithdrawnAtUtc == null)
            .MaxAsync(c => (DateTime?)c.CreatedAt, cancellationToken);
        if (latestNote == null)
            return false;

        // Dùng lượt soạn chứ không dùng mốc sửa file: lượt soạn có thể giữ nguyên nội dung một cách có chủ ý.
        return !await db.AgentTasks.AsNoTracking().AnyAsync(t => t.ProjectId == projectId
            && t.Type == AgentTaskType.RequirementAnalysis
            && t.Status == AgentTaskStatus.Completed
            && t.CreatedAt >= latestNote
            && t.Output != RequirementDraftMarkers.NeedsMoreInfo, cancellationToken);
    }
}
