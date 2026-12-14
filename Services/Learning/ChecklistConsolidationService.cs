using System.Text;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Llm;
using ICOGenerator.Services.Llm.CallLogs;
using ICOGenerator.Services.Prompts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;

namespace ICOGenerator.Services.Learning;

/// <summary>
/// Vòng GỘP checklist học được: một lời gọi LLM đọc cả một bucket và chỉ ra các mục trùng ý nhau, rồi gộp
/// chúng về một mục (<see cref="ChecklistItemStatus.Merged"/>, số dự án và các lần gặp chuyển sang mục giữ
/// lại).
///
/// <para>
/// Vì sao cần dù vòng harvest đã có mã <c>reinforces</c>: model của mỗi vòng harvest chỉ so MỘT dự án với
/// checklist, nên vẫn có lúc nó viết lại một ý đã có thành câu khác; và dữ liệu tích từ trước khi có mã
/// tham chiếu thì đã trùng sẵn. Không ai dọn thì bucket đầy dần những câu na ná nhau, đẩy bài học thật ra
/// khỏi trần, và người quản trị phải tự đọc hàng trăm dòng để nhận ra.
/// </para>
///
/// <para>
/// <b>Kích hoạt theo LƯỢNG chứ không theo lịch:</b> một bucket có từ <see cref="UnreviewedItemsToTrigger"/>
/// mục chưa vòng gộp nào xét (<see cref="AgentChecklistItem.ConsolidatedAt"/> null) thì vòng drain kế tiếp
/// gộp nó. 100 dự án/ngày ⇒ gộp thường xuyên; tuần yên ắng ⇒ không tốn lời gọi nào. Chạy trong
/// <see cref="RequirementMemoryHarvester"/> (cùng cửa với các vòng harvest) chứ không phải job Hangfire vì
/// mọi lời gọi model phải gắn một dự án (log chi phí + budget guard) — chi phí tính cho dự án đang drain,
/// giống chi phí harvest. Mỗi lần drain gộp tối đa MỘT bucket để không kéo dài task đang chờ.
/// </para>
///
/// <para>
/// <b>Không viết lại chữ, không đụng mục người dùng đã tắt:</b> mục giữ lại giữ nguyên lời văn (có thể đã
/// được người quản trị sửa tay), mục bị gộp vẫn hiện và bật lại được — gộp sai thì hoàn tác bằng một cú
/// tick. Fail-open như các vòng harvest: lời gọi lỗi thì không đánh dấu gì, lần drain sau thử lại.
/// </para>
/// </summary>
public class ChecklistConsolidationService
{
    /// <summary>Số mục chưa được xét trong một bucket để kích hoạt vòng gộp.</summary>
    public const int UnreviewedItemsToTrigger = 10;

    // Trần số mục đưa vào một lời gọi — đủ phủ trần đang dùng (25) + mục chờ + mục nghỉ của một bucket bận.
    private const int MaxItemsPerConsolidation = 120;

    private static readonly ChecklistItemStatus[] Reviewable =
    {
        ChecklistItemStatus.Active, ChecklistItemStatus.Pending, ChecklistItemStatus.DisabledByOverflow
    };

    private readonly AppDbContext _db;
    private readonly ILlmClient _llm;
    private readonly PromptTemplateService _prompts;
    private readonly ChecklistNoteStore _noteStore;
    private readonly ILogger<ChecklistConsolidationService> _logger;

    public ChecklistConsolidationService(
        AppDbContext db,
        ILlmClient llm,
        PromptTemplateService prompts,
        ChecklistNoteStore noteStore,
        ILogger<ChecklistConsolidationService> logger)
    {
        _db = db;
        _llm = llm;
        _prompts = prompts;
        _noteStore = noteStore;
        _logger = logger;
    }

    /// <summary>
    /// Gộp bucket cần gộp nhất (nhiều mục chưa xét nhất, vượt ngưỡng), nếu có. Chi phí lời gọi tính cho
    /// <paramref name="projectId"/> — dự án đang drain. Mọi lỗi đều nuốt + log.
    /// </summary>
    public async Task TryConsolidateAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        try
        {
            var candidate = await _db.AgentChecklistItems
                .AsNoTracking()
                .Where(x => x.ConsolidatedAt == null && Reviewable.Contains(x.Status))
                .GroupBy(x => new { x.AgentId, x.DepartmentCode })
                .Select(g => new { g.Key.AgentId, g.Key.DepartmentCode, Count = g.Count() })
                .Where(g => g.Count >= UnreviewedItemsToTrigger)
                .OrderByDescending(g => g.Count)
                .FirstOrDefaultAsync(cancellationToken);
            if (candidate == null)
                return;

            var agent = await _db.Agents
                .Include(a => a.AiModel)
                .FirstOrDefaultAsync(a => a.Id == candidate.AgentId, cancellationToken);
            if (agent?.AiModel == null)
                return; // chưa gắn model ⇒ để nguyên, lần drain sau (khi đã cấu hình) gộp bù.

            var now = DateTime.UtcNow;
            var items = (await _db.AgentChecklistItems
                    .AsNoTracking()
                    .Where(x => x.AgentId == agent.Id && x.DepartmentCode == candidate.DepartmentCode && Reviewable.Contains(x.Status))
                    .ToListAsync(cancellationToken))
                // Mục CHƯA xét đứng trước (chính chúng kích hoạt vòng này), rồi tới mục đã xét điểm cao làm
                // mốc so sánh. Bucket quá lớn thì phần đuôi để vòng sau.
                .OrderBy(x => x.ConsolidatedAt == null ? 0 : 1)
                .ThenByDescending(x => ChecklistNoteStore.Score(x, now))
                .ThenBy(x => x.CreatedAt)
                .Take(MaxItemsPerConsolidation)
                .ToList();

            var refs = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
            var plan = await AskAsync(agent, items, refs, projectId, cancellationToken);
            if (plan == null)
                return; // fail-open: không đánh dấu ConsolidatedAt ⇒ lần drain sau thử lại.

            await ApplyAsync(agent, candidate.DepartmentCode, items.Select(x => x.Id).ToList(),
                new ChecklistHarvestContext(string.Empty, refs), plan, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not consolidate the learned checklist (triggered by project {ProjectId}).", projectId);
        }
    }

    /// <summary>
    /// Áp một kế hoạch gộp lên bucket, dưới khóa ghi của agent và trên dữ liệu đọc lại MỚI (giữa lúc gọi
    /// model và lúc áp, một vòng harvest có thể đã ghi). Đánh dấu đã xét cho mọi mục trong
    /// <paramref name="reviewedIds"/>. Tách riêng để test áp kế hoạch mà không cần model.
    /// </summary>
    public async Task<int> ApplyAsync(
        Agent agent,
        string? departmentCode,
        IReadOnlyCollection<Guid> reviewedIds,
        ChecklistHarvestContext refs,
        ChecklistConsolidationPlan plan,
        CancellationToken cancellationToken = default)
    {
        var bucket = ChecklistNoteStore.Normalize(departmentCode);
        using var _ = await ChecklistAgentLock.AcquireAsync(agent.Id, cancellationToken);

        var items = await _noteStore.LoadFreshAsync(agent.Id, bucket, includeCommon: false, cancellationToken);
        var byId = items.ToDictionary(x => x.Id);
        var now = DateTime.UtcNow;
        var merged = 0;

        foreach (var group in plan.Groups)
        {
            if (!refs.TryResolve(group.Keep, out var keepId) || !byId.TryGetValue(keepId, out var keepItem))
                continue;
            var keep = ChecklistNoteStore.FollowMerge(keepItem, byId);
            if (!Reviewable.Contains(keep.Status))
                continue; // mục giữ lại đã bị người dùng tắt giữa chừng ⇒ không gộp gì vào nó.

            foreach (var reference in group.Merge)
            {
                if (!refs.TryResolve(reference, out var mergeId) || !byId.TryGetValue(mergeId, out var item))
                    continue;
                if (item.Id == keep.Id || !Reviewable.Contains(item.Status))
                    continue; // tự gộp vào mình, đã gộp ở nhóm trước, hoặc người dùng đã tắt ⇒ bỏ.

                await MergeIntoAsync(keep, item, now, cancellationToken);
                merged++;
            }
        }

        foreach (var id in reviewedIds)
        {
            if (byId.TryGetValue(id, out var item))
                item.ConsolidatedAt = now;
        }

        ChecklistNoteStore.Rebalance(items, now);
        await _db.SaveChangesAsync(cancellationToken);

        if (merged > 0)
            _logger.LogInformation("Merged {Count} duplicate checklist item(s) for {Role} (bucket {Bucket}).", merged, agent.RoleKey, bucket ?? "common");
        return merged;
    }

    // Chuyển số dự án + các lần gặp của `item` sang `keep`. Lần gặp của cùng một dự án đã có ở `keep` thì
    // bỏ (unique (mục, dự án)) và không cộng số — một dự án vẫn chỉ là một dự án.
    private async Task MergeIntoAsync(AgentChecklistItem keep, AgentChecklistItem item, DateTime now, CancellationToken cancellationToken)
    {
        var sightings = await _db.AgentChecklistSightings
            .Where(s => s.ItemId == keep.Id || s.ItemId == item.Id)
            .ToListAsync(cancellationToken);
        var keepProjects = sightings.Where(s => s.ItemId == keep.Id && s.ProjectId != null)
            .Select(s => s.ProjectId!.Value).ToHashSet();

        var overlap = 0;
        foreach (var sighting in sightings.Where(s => s.ItemId == item.Id))
        {
            if (sighting.ProjectId is Guid pid && !keepProjects.Add(pid))
            {
                _db.AgentChecklistSightings.Remove(sighting);
                overlap++;
            }
            else
            {
                sighting.ItemId = keep.Id;
            }
        }

        keep.ProjectCount = Math.Max(1, keep.ProjectCount) + Math.Max(0, Math.Max(1, item.ProjectCount) - overlap);
        if (item.LastSeenAt > keep.LastSeenAt)
            keep.LastSeenAt = item.LastSeenAt;
        keep.UpdatedAt = now;

        // Mục giữ lại đang chờ/nghỉ mà nhận một mục đang dùng (hoặc đã đủ số dự án) thì vào lại cuộc tranh
        // chỗ — gộp không được làm một bài học đang có hiệu lực biến mất khỏi prompt.
        if (keep.Status != ChecklistItemStatus.Active
            && (item.Status == ChecklistItemStatus.Active || keep.ProjectCount >= ChecklistNoteStore.MinProjectsToActivate))
            keep.Status = ChecklistItemStatus.Active;

        item.Status = ChecklistItemStatus.Merged;
        item.MergedIntoId = keep.Id;
        item.UpdatedAt = now;
    }

    private async Task<ChecklistConsolidationPlan?> AskAsync(
        Agent agent,
        List<AgentChecklistItem> items,
        Dictionary<string, Guid> refs,
        Guid projectId,
        CancellationToken cancellationToken)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"## Vai sở hữu checklist: {agent.RoleKey.GetTitle()}");
        sb.AppendLine();
        sb.AppendLine("## Các mục của checklist (mã, trạng thái, số dự án đã gặp, nội dung)");
        foreach (var item in items)
        {
            var code = $"C{refs.Count + 1}";
            refs[code] = item.Id;
            var state = item.Status switch
            {
                ChecklistItemStatus.Active => "đang dùng",
                ChecklistItemStatus.Pending => "đang chờ",
                _ => "đang nghỉ"
            };
            sb.AppendLine($"- [{code}] ({state}, {Math.Max(1, item.ProjectCount)} dự án) {item.Text}");
        }

        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, _prompts.Get("Shared/checklist-consolidate.v1.md")),
            new(ChatRole.User, sb.ToString())
        };

        var (result, structured) = await _llm.ChatStructuredAsync<ChecklistConsolidationPlan>(
            agent.AiModel!, messages, new ModelCallLogContext(projectId, agent, "ChecklistConsolidate"),
            cancellationToken: cancellationToken);

        if (!result.IsSuccess)
            return null;

        var plan = structured ?? LlmJson.TryDeserialize<ChecklistConsolidationPlan>(result.Content, requireKnownProperty: true);
        if (plan != null)
            return plan;

        // Gọi được mà không đọc nổi ⇒ coi như "không có gì để gộp" và vẫn đánh dấu đã xét, như các vòng
        // harvest: thử lại đúng tập đó chỉ tốn thêm.
        _logger.LogWarning("Checklist consolidation for {Role} returned unparseable output.", agent.RoleKey);
        return new ChecklistConsolidationPlan();
    }
}
