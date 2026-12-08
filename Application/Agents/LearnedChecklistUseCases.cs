using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Organization;
using ICOGenerator.Services.Requirements;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.Agents;

/// <summary>Một dự án đã đóng góp bài học vào một bucket checklist (để trang quản trị truy nguồn).</summary>
public record ChecklistSourceProject(Guid ProjectId, string Name);

/// <summary>
/// Một bài học trong checklist học được, kèm ĐÚNG những gì cần để người quản trị phán đoán nó đúng hay
/// sai: nội dung, vì sao rút ra, bằng chứng gốc, dự án nguồn, đang bật hay tắt — và đã bao nhiêu dự án gặp
/// lại nó (<see cref="ProjectCount"/>): tín hiệu phân biệt bài học thật với chuyện riêng của một dự án.
/// </summary>
public record LearnedChecklistItemVm(
    Guid Id,
    string Text,
    string? Rationale,
    string? Evidence,
    ChecklistItemSource SourceKind,
    Guid? SourceProjectId,
    string? SourceProjectName,
    ChecklistItemStatus Status,
    DateTime CreatedAt,
    int ProjectCount,
    DateTime LastSeenAt,
    IReadOnlyList<ChecklistSourceProject> SeenIn,
    string? MergedIntoText)
{
    public bool IsActive => Status == ChecklistItemStatus.Active;

    /// <summary>Mới học trong 7 ngày gần đây — để người quản trị soi trước những bài học chưa ai kịp xem.</summary>
    public bool IsRecent => CreatedAt >= DateTime.UtcNow.AddDays(-7);

    /// <summary>Do HỆ THỐNG cất đi (vượt trần, bị gộp) — trang quản trị gập chúng lại để không lấn phần cần đọc.</summary>
    public bool IsSetAside => Status is ChecklistItemStatus.DisabledByOverflow or ChecklistItemStatus.Merged;
}

/// <summary>
/// Một bucket "checklist học được": bucket CHUNG (<see cref="DepartmentCode"/> = null) hoặc bucket của
/// một phòng ban, cùng các bài học của nó. <see cref="DepartmentName"/> là tên phòng tra từ OrgUnits để
/// hiển thị — mã trần ("50123") không nói gì với người đọc trang này; null khi mã không còn tra được.
///
/// <para>
/// <see cref="Items"/> đã SẮP sẵn theo thứ tự trang hiển thị: đang dùng (điểm cao trước) → đang chờ dự án
/// thứ hai (gặp nhiều trước) → người dùng đã tắt → do hệ thống cất đi. Nhóm cuối chỉ chở tối đa
/// <see cref="GetLearnedChecklistQuery.MaxSetAsideShown"/> mục gần nhất; <see cref="SetAsideCount"/> là tổng
/// thật — chạy lâu ngày nhóm này lên tới hàng nghìn dòng, đổ hết ra là chôn phần cần đọc.
/// </para>
/// </summary>
public record LearnedChecklistBucket(
    string? DepartmentCode,
    string? DepartmentName,
    IReadOnlyList<LearnedChecklistItemVm> Items,
    DateTime? UpdatedAt,
    int SetAsideCount)
{
    /// <summary>Nhãn hiển thị của bucket: tên phòng nếu tra được, ngược lại chính mã.</summary>
    public string? DepartmentLabel => DepartmentName ?? DepartmentCode;

    public int ActiveCount => Items.Count(i => i.IsActive);

    public int PendingCount => Items.Count(i => i.Status == ChecklistItemStatus.Pending);

    /// <summary>Tổng số mục của bucket, kể cả mục bị cất đi không được nạp lên trang.</summary>
    public int TotalCount => Items.Count(i => !i.IsSetAside) + SetAsideCount;

    /// <summary>Dự án nào đã đóng góp bài học vào bucket này — suy từ nguồn và các lần gặp của từng mục.</summary>
    public IReadOnlyList<ChecklistSourceProject> Sources => Items
        .SelectMany(i => i.SeenIn)
        .GroupBy(p => p.ProjectId)
        .Select(g => g.First())
        .ToList();
}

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

/// <summary>Một dòng người dùng gửi lên từ form checklist (tick bật/tắt + nội dung đã sửa tại chỗ).</summary>
public class ChecklistItemInput
{
    public Guid Id { get; set; }
    public string? Text { get; set; }
    public bool Enabled { get; set; }
}

public enum SaveLearnedChecklistResult { Ok, AgentNotConfigured }

/// <summary>
/// Ghi lại thao tác của người quản trị trên một bucket checklist: bật/tắt từng bài học, sửa lời văn của
/// mục, xóa hẳn một mục, hoặc tắt cả bucket.
///
/// <para>
/// TẮT (giữ mục lại) chứ không xóa là mặc định có chủ ý: mục đã tắt vừa bật lại được, vừa được gửi cho
/// vòng harvest sau như danh sách cấm — trước đây xóa chữ trong ô text thì dự án sau lộ lại đúng khoảng
/// trống là bài học sai quay về y hệt. Xóa hẳn chỉ dành cho mục rác thật sự.
/// </para>
/// </summary>
public class SaveLearnedChecklistUseCase
{
    private readonly AppDbContext _db;

    public SaveLearnedChecklistUseCase(AppDbContext db)
    {
        _db = db;
    }

    /// <summary>Áp trạng thái bật/tắt và lời văn người dùng gửi lên cho các mục của MỘT bucket.</summary>
    public async Task<SaveLearnedChecklistResult> SaveAsync(AgentRoleKey role, string? departmentCode, IReadOnlyList<ChecklistItemInput> inputs, CancellationToken cancellationToken = default)
    {
        var items = await LoadBucketAsync(role, departmentCode, cancellationToken);
        if (items == null)
            return SaveLearnedChecklistResult.AgentNotConfigured;

        var byId = items.ToDictionary(x => x.Id);
        foreach (var input in inputs)
        {
            if (!byId.TryGetValue(input.Id, out var item))
                continue; // mục đã bị xóa ở tab khác — bỏ qua thay vì dựng lại.

            var text = (input.Text ?? string.Empty).Trim();
            if (text.Length > 0 && text != item.Text)
            {
                item.Text = text.Length > 400 ? text[..400] : text;
                item.UpdatedAt = DateTime.UtcNow;
            }

            // Chỉ đổi trạng thái khi tick KHÁC trạng thái đang thấy. Trước đây mọi ô bỏ tick đều thành
            // "người dùng tắt", nên bấm Lưu một lần là biến mọi mục do HỆ THỐNG cất đi (vượt trần, đang chờ,
            // đã gộp) thành danh sách cấm — bài học chưa ai bác bỏ bị chặn vĩnh viễn.
            if (input.Enabled && item.Status != ChecklistItemStatus.Active)
            {
                item.Status = ChecklistItemStatus.Active; // bật tay mục đang chờ/nghỉ/đã gộp.
                item.MergedIntoId = null;
                item.UpdatedAt = DateTime.UtcNow;
            }
            else if (!input.Enabled && item.Status == ChecklistItemStatus.Active)
            {
                item.Status = ChecklistItemStatus.DisabledByUser;
                item.UpdatedAt = DateTime.UtcNow;
            }
        }

        await _db.SaveChangesAsync(cancellationToken);
        return SaveLearnedChecklistResult.Ok;
    }

    /// <summary>Tắt mọi bài học của một bucket — vai đó thôi áp dụng cả nhóm, nhưng vẫn xem lại/bật lại được.</summary>
    public async Task<SaveLearnedChecklistResult> DisableBucketAsync(AgentRoleKey role, string? departmentCode, CancellationToken cancellationToken = default)
    {
        var items = await LoadBucketAsync(role, departmentCode, cancellationToken);
        if (items == null)
            return SaveLearnedChecklistResult.AgentNotConfigured;

        foreach (var item in items.Where(x => x.Status == ChecklistItemStatus.Active))
        {
            item.Status = ChecklistItemStatus.DisabledByUser;
            item.UpdatedAt = DateTime.UtcNow;
        }

        await _db.SaveChangesAsync(cancellationToken);
        return SaveLearnedChecklistResult.Ok;
    }

    /// <summary>
    /// Chặn một mục KHÔNG đang dùng (đang chờ, đang nghỉ, đã gộp): chuyển sang "người dùng tắt", tức vào
    /// danh sách cấm của mọi vòng harvest sau. Ô tick không làm được việc này — bỏ tick một mục vốn đã không
    /// tick thì không đổi gì (xem <see cref="SaveAsync"/>).
    /// </summary>
    public async Task<SaveLearnedChecklistResult> BlockAsync(AgentRoleKey role, Guid itemId, CancellationToken cancellationToken = default)
    {
        var item = await _db.AgentChecklistItems
            .FirstOrDefaultAsync(x => x.Id == itemId && x.Agent.RoleKey == role, cancellationToken);
        if (item != null && item.Status != ChecklistItemStatus.DisabledByUser)
        {
            item.Status = ChecklistItemStatus.DisabledByUser;
            item.MergedIntoId = null;
            item.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(cancellationToken);
        }

        return SaveLearnedChecklistResult.Ok;
    }

    /// <summary>Xóa hẳn một mục. Lưu ý: mục biến mất khỏi danh sách cấm nên vòng harvest sau CÓ THỂ học lại.</summary>
    public async Task<SaveLearnedChecklistResult> DeleteAsync(AgentRoleKey role, Guid itemId, CancellationToken cancellationToken = default)
    {
        // Rào vai vào chính câu lệnh xóa: id đi qua form nên một id của vai KHÁC không được phép xóa từ
        // trang của vai này, dù người bấm có đủ quyền AgentsManage.
        var item = await _db.AgentChecklistItems
            .FirstOrDefaultAsync(x => x.Id == itemId && x.Agent.RoleKey == role, cancellationToken);
        if (item != null)
        {
            _db.AgentChecklistItems.Remove(item);
            await _db.SaveChangesAsync(cancellationToken);
        }

        return SaveLearnedChecklistResult.Ok;
    }

    // null = CHƯA CÓ agent nào cho vai này (khác hẳn "vai có agent nhưng bucket rỗng" — trường hợp đó trả
    // danh sách rỗng và mọi thao tác đều là no-op hợp lệ).
    private async Task<List<AgentChecklistItem>?> LoadBucketAsync(AgentRoleKey role, string? departmentCode, CancellationToken cancellationToken)
    {
        if (!await _db.Agents.AnyAsync(a => a.RoleKey == role, cancellationToken))
            return null;

        var bucket = string.IsNullOrWhiteSpace(departmentCode) ? null : departmentCode.Trim();
        return await _db.AgentChecklistItems
            .Where(x => x.Agent.RoleKey == role && x.DepartmentCode == bucket)
            .ToListAsync(cancellationToken);
    }
}
