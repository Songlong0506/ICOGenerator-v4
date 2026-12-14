using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Learning;
using ICOGenerator.Services.Organization;
using ICOGenerator.Services.Requirements;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.Agents;

/// <summary>
/// Trang quản trị "checklist học được" của MỘT vai.
///
/// <para>
/// Vì sao cần: các vòng harvest tự bồi bài học vào những bucket này, và mọi dự án sau đó đều nạp chúng
/// vào prompt của vai — checklist của BA vào mỗi lượt chat phỏng vấn
/// (<c>ChecklistGapMemoryService</c> / <c>PocFeedbackMemoryService</c>),
/// checklist của Technical Lead / Developer / Tester vào mỗi bước delivery họ chạy
/// (<c>StageRevisionMemoryService</c>). Không có màn hình này thì một bài học rút sai từ một dự án cá biệt
/// sẽ âm thầm làm nhiễu mọi dự án sau — không ai biết để gỡ.
/// </para>
///
/// <para>
/// Mỗi mục mang theo LÝ DO rút ra + trích dẫn bằng chứng + dự án nguồn: "cái này ở đâu ra" là câu hỏi
/// đầu tiên khi thấy một mục lạ, và người quản trị không có cách nào khác để trả lời.
/// </para>
///
/// <para>
/// Lọc theo VAI (<c>Agent.RoleKey</c>) chứ không theo một agent đã chọn sẵn: nếu DB lỡ có hai agent cùng
/// vai thì mỗi vòng harvest có thể ghi vào agent khác nhau, và một trang chỉ đọc MỘT agent sẽ giấu mất
/// phần đang thật sự được nạp vào prompt — đúng thứ trang này sinh ra để phơi bày.
/// </para>
/// </summary>
public class GetLearnedChecklistQuery
{
    private readonly AppDbContext _db;
    private readonly OrgChartProvider _orgChart;

    public GetLearnedChecklistQuery(AppDbContext db, OrgChartProvider orgChart)
    {
        _db = db;
        _orgChart = orgChart;
    }

    /// <summary>Số mục "do hệ thống cất đi" tối đa nạp lên trang cho mỗi bucket (gần nhất trước).</summary>
    public const int MaxSetAsideShown = 50;

    /// <summary>Số dự án tối đa liệt kê tên cho một mục — còn lại chỉ đếm.</summary>
    private const int MaxSeenInNamesPerItem = 8;

    private static readonly ChecklistItemStatus[] SetAsideStatuses =
    {
        ChecklistItemStatus.DisabledByOverflow, ChecklistItemStatus.Merged
    };

    public async Task<IReadOnlyList<LearnedChecklistBucket>> ExecuteAsync(AgentRoleKey role, CancellationToken cancellationToken = default)
    {
        // Không đòi model: trang này chỉ đọc/sửa dữ liệu, không gọi LLM.
        var shown = await _db.AgentChecklistItems.AsNoTracking()
            .Where(x => x.Agent.RoleKey == role && !SetAsideStatuses.Contains(x.Status))
            .ToListAsync(cancellationToken);

        // Mục do hệ thống cất đi: đếm đủ, nhưng chỉ nạp vài chục mục gần nhất mỗi bucket.
        var setAsideCounts = await _db.AgentChecklistItems.AsNoTracking()
            .Where(x => x.Agent.RoleKey == role && SetAsideStatuses.Contains(x.Status))
            .GroupBy(x => x.DepartmentCode)
            .Select(g => new { DepartmentCode = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);
        foreach (var bucket in setAsideCounts)
        {
            shown.AddRange(await _db.AgentChecklistItems.AsNoTracking()
                .Where(x => x.Agent.RoleKey == role && SetAsideStatuses.Contains(x.Status) && x.DepartmentCode == bucket.DepartmentCode)
                .OrderByDescending(x => x.UpdatedAt)
                .ThenBy(x => x.Id)
                .Take(MaxSetAsideShown)
                .ToListAsync(cancellationToken));
        }

        var itemIds = shown.Select(x => x.Id).ToList();
        var sightings = itemIds.Count == 0
            ? new List<(Guid ItemId, Guid ProjectId)>()
            : (await _db.AgentChecklistSightings.AsNoTracking()
                    .Where(s => itemIds.Contains(s.ItemId) && s.ProjectId != null)
                    .OrderByDescending(s => s.SeenAt)
                    .Select(s => new { s.ItemId, ProjectId = s.ProjectId!.Value })
                    .ToListAsync(cancellationToken))
                .Select(s => (s.ItemId, s.ProjectId))
                .ToList();
        var seenByItem = sightings.GroupBy(s => s.ItemId).ToDictionary(g => g.Key, g => g.Select(s => s.ProjectId).Distinct().ToList());

        // Tên dự án nguồn tra riêng (một query) thay vì join: khóa nullable + dự án đã xóa (FK SetNull)
        // làm join dễ nuốt mất chính những mục không truy được nguồn — vốn là mục cần soi nhất.
        var sourceIds = shown.Where(x => x.SourceProjectId != null).Select(x => x.SourceProjectId!.Value)
            .Concat(sightings.Select(s => s.ProjectId))
            .Distinct()
            .ToList();
        var projectNames = sourceIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await _db.Projects.AsNoTracking()
                .Where(p => sourceIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p.Name, cancellationToken);

        // Lời văn của mục giữ lại, cho dòng "đã gộp vào …" — mục giữ lại có thể không nằm trong tập đã nạp.
        var mergeTargetIds = shown.Where(x => x.MergedIntoId != null).Select(x => x.MergedIntoId!.Value).Distinct().ToList();
        var mergeTargets = mergeTargetIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await _db.AgentChecklistItems.AsNoTracking()
                .Where(x => mergeTargetIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.Text, cancellationToken);

        var chart = await _orgChart.GetAsync(cancellationToken);
        var now = DateTime.UtcNow;

        IReadOnlyList<ChecklistSourceProject> SeenIn(AgentChecklistItem item)
        {
            var ids = seenByItem.TryGetValue(item.Id, out var list) ? list : new List<Guid>();
            if (ids.Count == 0 && item.SourceProjectId != null)
                ids = new List<Guid> { item.SourceProjectId.Value };
            return ids
                .Where(projectNames.ContainsKey)
                .Take(MaxSeenInNamesPerItem)
                .Select(id => new ChecklistSourceProject(id, projectNames[id]))
                .ToList();
        }

        return shown
            .GroupBy(x => x.DepartmentCode)
            .OrderBy(g => g.Key == null ? 0 : 1)
            .ThenBy(g => g.Key)
            .Select(g => new LearnedChecklistBucket(
                g.Key,
                chart.Find(g.Key)?.DisplayName,
                Order(g, now).Select(x => new LearnedChecklistItemVm(
                    x.Id,
                    x.Text,
                    x.Rationale,
                    x.Evidence,
                    x.SourceKind,
                    x.SourceProjectId,
                    x.SourceProjectId != null && projectNames.TryGetValue(x.SourceProjectId.Value, out var name) ? name : null,
                    x.Status,
                    x.CreatedAt,
                    Math.Max(1, x.ProjectCount),
                    x.LastSeenAt,
                    SeenIn(x),
                    x.MergedIntoId != null && mergeTargets.TryGetValue(x.MergedIntoId.Value, out var target) ? target : null)).ToList(),
                g.Max(x => x.UpdatedAt),
                setAsideCounts.FirstOrDefault(c => c.DepartmentCode == g.Key)?.Count ?? 0))
            .ToList();
    }

    // Thứ tự đọc của trang: thứ đang ảnh hưởng tới prompt trước, thứ chờ người quyết sau, thứ đã xong cuối.
    private static IEnumerable<AgentChecklistItem> Order(IEnumerable<AgentChecklistItem> items, DateTime now) => items
        .OrderBy(x => x.Status switch
        {
            ChecklistItemStatus.Active => 0,
            ChecklistItemStatus.Pending => 1,
            ChecklistItemStatus.DisabledByUser => 2,
            _ => 3
        })
        .ThenByDescending(x => x.Status == ChecklistItemStatus.Active ? ChecklistNoteStore.Score(x, now) : 0)
        .ThenByDescending(x => x.Status == ChecklistItemStatus.Pending ? x.ProjectCount : 0)
        .ThenByDescending(x => x.Status == ChecklistItemStatus.Active || x.Status == ChecklistItemStatus.Pending ? x.LastSeenAt : x.UpdatedAt)
        .ThenBy(x => x.Id);
}
