using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using ICOGenerator.Services.Learning;

namespace ICOGenerator.Application.Agents;

/// <summary>Nạp các mục của MỘT bucket checklist học được, dùng chung cho các use case ghi bucket.</summary>
internal static class LearnedChecklistBucketLoader
{
    // null = CHƯA CÓ agent nào cho vai này (khác hẳn "vai có agent nhưng bucket rỗng" — trường hợp đó trả
    // danh sách rỗng và mọi thao tác đều là no-op hợp lệ).
    public static async Task<List<AgentChecklistItem>?> LoadAsync(AppDbContext db, AgentRoleKey role, string? departmentCode, CancellationToken cancellationToken)
    {
        if (!await db.Agents.AnyAsync(a => a.RoleKey == role, cancellationToken))
            return null;

        var bucket = ChecklistNoteStore.Normalize(departmentCode);
        return await db.AgentChecklistItems
            .Where(x => x.Agent.RoleKey == role && x.DepartmentCode == bucket)
            .ToListAsync(cancellationToken);
    }
}
