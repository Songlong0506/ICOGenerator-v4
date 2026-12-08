using System.Text;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Organization;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Services.Requirements;

/// <summary>
/// Kho "checklist học được" của BA — mỗi bài học là MỘT dòng <see cref="AgentChecklistItem"/>, gom theo
/// BUCKET: bucket CHUNG (<c>departmentCode = null</c>, áp dụng mọi dự án) và bucket THEO PHÒNG BAN (bài
/// học của phòng kho không làm nhiễu phỏng vấn của phòng nhân sự). Hai đường ghi
/// (<see cref="ChecklistGapMemoryService"/>, <see cref="PocFeedbackMemoryService"/>) và đường nạp cho lượt
/// chat đều đi qua đây để cùng một cách chọn bucket — xem <see cref="ResolveBucketAsync"/>.
///
/// <para>
/// Hai luật sống còn của kho này:
/// <list type="number">
///   <item><b>Chỉ <see cref="AgentChecklistItem.Text"/> đi vào prompt.</b> Lý do/bằng chứng của mỗi mục
///         chỉ phục vụ trang quản trị — nhồi chúng vào prompt là bắt MỌI lượt chat của mọi dự án cùng
///         bucket trả token cho phần chỉ con người đọc.</item>
///   <item><b>Bài học người dùng đã tắt không bao giờ được học lại.</b> Vòng harvest nhận mục NGƯỜI DÙNG
///         tắt làm danh sách cấm, và <see cref="MergeHarvestAsync"/> chặn trùng lần nữa ở tầng dữ liệu —
///         trước đây xóa một mục sai trong blob thì dự án sau lộ lại đúng khoảng trống là nó quay về y hệt.
///         Mục do HỆ THỐNG cất đi (vượt trần, bị gộp) KHÔNG thuộc danh sách cấm: chưa ai bác bỏ chúng.</item>
/// </list>
/// </para>
///
/// <para>
/// Chạy lâu ngày với nhiều dự án, kho này phải chống được bài học na ná nhau dồn lên — xem
/// docs/requirement-flow.md#chống-trùng-và-nhiễu-khi-checklist-lớn-dần. Tóm tắt: khoảng trống gặp lại
/// thì GHI THÊM MỘT LẦN GẶP cho mục cũ thay vì thêm mục mới (<see cref="AgentChecklistItem.ProjectCount"/>);
/// mục mới chờ dự án thứ hai xác nhận mới vào prompt (<see cref="ChecklistItemStatus.Pending"/>); vượt trần
/// thì đẩy ra mục có ĐIỂM thấp nhất chứ không phải mục cũ nhất (<see cref="Score"/>); mọi lần ghi đi qua
/// khóa theo agent nên hai vòng harvest song song không cùng thêm một câu.
/// </para>
/// </summary>
public class ChecklistNoteStore
{
    /// <summary>
    /// Trần số mục ĐANG DÙNG của một bucket. Vượt trần thì mục có ĐIỂM thấp nhất (<see cref="Score"/>) tự
    /// chuyển <see cref="ChecklistItemStatus.DisabledByOverflow"/> (vẫn hiện trên trang quản trị, bật lại
    /// được, và tự quay lại khi một dự án gặp lại nó).
    /// </summary>
    public const int MaxActiveItemsPerBucket = 25;

    /// <summary>Trần số bài học MỚI nhận từ MỘT vòng harvest — một dự án không thể đổ ập cả chục mục vào bộ nhớ chung. Lần gặp lại mục cũ không tính.</summary>
    public const int MaxLessonsPerHarvest = 5;

    /// <summary>
    /// Số dự án KHÁC NHAU phải gặp cùng một khoảng trống thì bài học mới tự bật. 1 dự án = có thể chỉ là
    /// chuyện riêng của dự án đó; 2 = đã lặp lại. Người quản trị vẫn bật tay được mục đang chờ.
    /// </summary>
    public const int MinProjectsToActivate = 2;

    /// <summary>Mục chờ quá chừng này ngày mà không dự án nào gặp lại thì bị xóa hẳn — nó chưa từng vào prompt, giữ lại chỉ thêm nhiễu.</summary>
    public const int PendingExpiryDays = 90;

    /// <summary>Chu kỳ bán rã của điểm: sau chừng này ngày không ai gặp lại, một lần gặp chỉ còn đáng nửa.</summary>
    public const double ScoreHalfLifeDays = 90;

    // Trần các nhóm ngữ cảnh gửi cho vòng harvest. Không có trần thì sau vài tháng mỗi lời gọi chở cả
    // nghìn dòng: tốn token và model càng khó nhận ra ý trùng. Mục đang dùng đã có trần bucket riêng.
    private const int MaxPendingInHarvestContext = 40;
    private const int MaxDormantInHarvestContext = 25;
    private const int MaxBlockedInHarvestContext = 50;

    // Chặn trên số phần tử đọc từ MỘT phản hồi (mới + gặp lại) — phòng model trả cả trăm dòng rác.
    private const int MaxLessonsReadPerHarvest = 20;

    // Trần ký tự phần checklist của MỘT bucket khi nạp vào prompt — giữ đúng ngân sách của blob cũ
    // (MaxNotesChars = 4000), nhưng cắt theo RANH GIỚI MỤC thay vì cắt giữa câu như trước.
    private const int MaxCharsPerBucketInPrompt = 4000;

    private readonly AppDbContext _db;
    private readonly OrgChartProvider _orgChart;

    public ChecklistNoteStore(AppDbContext db, OrgChartProvider orgChart)
    {
        _db = db;
        _orgChart = orgChart;
    }

    /// <summary>
    /// Bucket của một dự án, suy từ ĐƠN VỊ YÊU CẦU của nó: mã phòng ban chứa đơn vị đó, hoặc null (bucket
    /// chung) khi dự án chưa gắn đơn vị / mã không còn tồn tại / chuỗi cấp trên không dẫn tới department nào.
    ///
    /// <para>
    /// Vì sao rơi về bucket CHUNG chứ không lấy chính orgUnit làm bucket (khác trang Usage, nơi orgUnit lẻ
    /// vẫn thành một nhóm): dữ liệu HR có ~200 orgUnit nhưng chỉ ~20 department. Cho orgUnit tự làm bucket là
    /// mở đường cho hàng trăm bucket, mỗi bucket vài mục — dưới xa ngưỡng
    /// <see cref="MaxActiveItemsPerBucket"/> mà bộ nhớ này cần để có ích. Bảng Usage phải cộng đủ chi phí
    /// nên không được bỏ nhóm nào; bộ nhớ thì thà gộp vào bucket chung còn hơn vụn ra vô dụng.
    /// </para>
    /// </summary>
    public async Task<string?> ResolveBucketAsync(string? orgUnitCode, CancellationToken cancellationToken = default)
    {
        var chart = await _orgChart.GetAsync(cancellationToken);
        return chart.FindDepartment(orgUnitCode)?.Code;
    }

    /// <summary>
    /// Ngữ cảnh gửi cho một vòng harvest ghi vào <paramref name="departmentCode"/>: mục của bucket đó, và
    /// — khi đó là bucket phòng ban — cả mục của bucket CHUNG, vì lượt chat nạp CẢ HAI: một ý đã có ở bucket
    /// chung mà lại học thêm vào bucket phòng ban thì agent đọc cùng một ý hai lần. KHÔNG track: lời gọi
    /// LLM chạy ngoài khóa, phần ghi đọc lại dữ liệu mới trong <see cref="MergeHarvestAsync"/>.
    /// </summary>
    public async Task<ChecklistHarvestContext> LoadHarvestContextAsync(Agent agent, string? departmentCode, CancellationToken cancellationToken = default)
    {
        var bucket = Normalize(departmentCode);
        var items = await _db.AgentChecklistItems
            .AsNoTracking()
            .Where(x => x.AgentId == agent.Id && (x.DepartmentCode == bucket || x.DepartmentCode == null))
            .ToListAsync(cancellationToken);

        return BuildHarvestContext(
            items.Where(x => x.DepartmentCode == bucket),
            bucket == null ? Array.Empty<AgentChecklistItem>() : items.Where(x => x.DepartmentCode == null),
            DateTime.UtcNow);
    }

    /// <summary>
    /// Dựng ngữ cảnh harvest từ các mục đã nạp. Mỗi mục còn có thể được GẶP LẠI (đang dùng, đang chờ, đang
    /// nghỉ vì đầy) mang một mã tham chiếu <c>[Cn]</c>: model thấy khoảng trống đã có thì trả mã đó ở
    /// <see cref="ChecklistLesson.Reinforces"/> thay vì viết lại thành một câu khác — câu viết lại là thứ
    /// so trùng theo chữ (<see cref="Fingerprint"/>) không bao giờ bắt được. Mục NGƯỜI DÙNG đã tắt đi riêng
    /// thành danh sách cấm, không có mã.
    /// </summary>
    public static ChecklistHarvestContext BuildHarvestContext(
        IEnumerable<AgentChecklistItem> bucketItems,
        IEnumerable<AgentChecklistItem> commonItems,
        DateTime now)
    {
        var refs = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        var sb = new StringBuilder();
        var own = bucketItems.ToList();
        var common = commonItems.ToList();

        void Section(string title, IEnumerable<AgentChecklistItem> items, bool withRefs)
        {
            var list = items.ToList();
            if (list.Count == 0)
                return;
            sb.AppendLine(title);
            foreach (var item in list)
            {
                if (withRefs)
                {
                    var code = $"C{refs.Count + 1}";
                    refs[code] = item.Id;
                    sb.AppendLine($"- [{code}] {item.Text}");
                }
                else
                {
                    sb.AppendLine($"- {item.Text}");
                }
            }
            sb.AppendLine();
        }

        IEnumerable<AgentChecklistItem> ByScore(IEnumerable<AgentChecklistItem> items) =>
            items.OrderByDescending(x => Score(x, now)).ThenBy(x => x.CreatedAt).ThenBy(x => x.Id);

        Section("## Checklist đang dùng (KHÔNG đề xuất lại các ý này — gặp lại thì trỏ mã của nó ở \"reinforces\")",
            ByScore(own.Where(x => x.Status == ChecklistItemStatus.Active)), withRefs: true);
        Section("## Checklist chung, đang áp dụng cho MỌI dự án (cũng KHÔNG đề xuất lại — gặp lại thì trỏ mã ở \"reinforces\")",
            ByScore(common.Where(x => x.Status == ChecklistItemStatus.Active)), withRefs: true);
        Section("## Bài học đang chờ dự án thứ hai xác nhận (gặp lại đúng khoảng trống này thì trỏ mã ở \"reinforces\" — đó chính là lần xác nhận)",
            own.Concat(common).Where(x => x.Status == ChecklistItemStatus.Pending)
                .OrderByDescending(x => x.LastSeenAt).ThenBy(x => x.Id).Take(MaxPendingInHarvestContext), withRefs: true);
        Section("## Bài học đang nghỉ vì checklist đã đầy (gặp lại thì trỏ mã ở \"reinforces\" để nó được dùng lại)",
            ByScore(own.Concat(common).Where(x => x.Status == ChecklistItemStatus.DisabledByOverflow)).Take(MaxDormantInHarvestContext), withRefs: true);
        Section("## Bài học đã bị loại (người dùng đã tắt — TUYỆT ĐỐI không đề xuất lại, cũng KHÔNG trỏ \"reinforces\" tới chúng)",
            own.Concat(common).Where(x => x.Status == ChecklistItemStatus.DisabledByUser)
                .OrderByDescending(x => x.UpdatedAt).ThenBy(x => x.Id).Take(MaxBlockedInHarvestContext), withRefs: false);

        return new ChecklistHarvestContext(sb.ToString().TrimEnd(), refs);
    }

    /// <summary>
    /// Ghi kết quả một vòng harvest vào bucket rồi <b>SaveChanges</b> — trong cùng lần lưu đó còn các thay
    /// đổi caller đã đặt sẵn trên cùng DbContext (con trỏ harvest, cờ hàng đợi), nên vẫn nguyên tử như trước.
    ///
    /// <para>Với mỗi bài học model trả về:</para>
    /// <list type="bullet">
    ///   <item>trỏ <see cref="ChecklistLesson.Reinforces"/> tới một mục có sẵn, HOẶC trùng chữ (bỏ hoa/thường,
    ///         dấu câu, khoảng trắng) với một mục có sẵn ⇒ <b>ghi thêm một lần gặp</b> cho mục đó: +1 dự án
    ///         nếu dự án này chưa từng gặp nó, mục đang chờ đủ <see cref="MinProjectsToActivate"/> dự án thì
    ///         tự bật, mục đang nghỉ vì đầy thì quay lại tranh chỗ;</item>
    ///   <item>trùng một mục NGƯỜI DÙNG đã tắt ⇒ bỏ qua — không phụ thuộc model có tuân thủ hay không;</item>
    ///   <item>còn lại ⇒ mục MỚI ở trạng thái <see cref="ChecklistItemStatus.Pending"/> (tối đa
    ///         <see cref="MaxLessonsPerHarvest"/> mục một vòng).</item>
    /// </list>
    ///
    /// <para>
    /// Phần đọc–ghi chạy dưới khóa theo agent (<see cref="ChecklistAgentLock"/>) và đọc lại bucket MỚI từ DB:
    /// worker chạy nhiều task song song, hai vòng harvest cùng bucket mà mỗi bên tự giữ một ảnh chụp riêng
    /// là cách hai dự án cùng thêm đúng một câu. Lời gọi LLM thì nằm NGOÀI khóa — khóa chỉ giữ vài truy vấn.
    /// </para>
    /// </summary>
    public async Task<ChecklistMergeOutcome> MergeHarvestAsync(
        Agent agent,
        string? departmentCode,
        ChecklistHarvestContext context,
        IEnumerable<ChecklistLesson> lessons,
        ChecklistItemSource sourceKind,
        Guid? sourceProjectId,
        CancellationToken cancellationToken = default)
    {
        var bucket = Normalize(departmentCode);
        using var _ = await ChecklistAgentLock.AcquireAsync(agent.Id, cancellationToken);

        var items = await LoadFreshAsync(agent.Id, bucket, includeCommon: bucket != null, cancellationToken);
        var byId = items.ToDictionary(x => x.Id);
        var sighted = await LoadSightedAsync(items, sourceProjectId, cancellationToken);
        var now = DateTime.UtcNow;

        // Danh sách cấm thắng mọi thứ: cùng dấu vân tay mà có một mục người dùng đã tắt thì không học,
        // kể cả khi bucket còn một mục khác (đang nghỉ, đã gộp) mang cùng câu.
        var blocked = items.Where(x => x.Status == ChecklistItemStatus.DisabledByUser)
            .Select(x => Fingerprint(x.Text)).ToHashSet(StringComparer.Ordinal);
        var byFingerprint = new Dictionary<string, AgentChecklistItem>(StringComparer.Ordinal);
        foreach (var item in items.Where(x => x.Status != ChecklistItemStatus.DisabledByUser)
                     .OrderBy(x => x.DepartmentCode == bucket ? 0 : 1).ThenBy(x => x.CreatedAt).ThenBy(x => x.Id))
            byFingerprint.TryAdd(Fingerprint(item.Text), item);

        var outcome = new ChecklistMergeOutcome();
        foreach (var lesson in lessons.Take(MaxLessonsReadPerHarvest))
        {
            var text = CleanLine(lesson.Text);
            var fingerprint = Fingerprint(text);
            if (fingerprint.Length > 0 && blocked.Contains(fingerprint))
                continue; // trùng mục người dùng đã tắt ⇒ không học lại.

            AgentChecklistItem? target = null;
            if (context.TryResolve(lesson.Reinforces, out var refId) && byId.TryGetValue(refId, out var referenced))
                target = FollowMerge(referenced, byId);
            if (target == null && fingerprint.Length > 0 && byFingerprint.TryGetValue(fingerprint, out var same))
                target = FollowMerge(same, byId);

            if (target != null)
            {
                if (target.Status == ChecklistItemStatus.DisabledByUser)
                    continue; // model trỏ vào mục bị cấm (hoặc mục giữ lại của nó đã bị tắt) ⇒ tôn trọng người dùng.
                Reinforce(target, sighted, lesson, sourceKind, sourceProjectId, now);
                outcome.Reinforced++;
                continue;
            }

            if (text.Length == 0 || outcome.Added >= MaxLessonsPerHarvest)
                continue;

            var created = new AgentChecklistItem
            {
                AgentId = agent.Id,
                DepartmentCode = bucket,
                Text = text.Length <= 400 ? text : text[..400],
                Rationale = Clamp(Clean(lesson.Rationale), 600),
                Evidence = Clamp(Clean(lesson.Evidence), 600),
                SourceKind = sourceKind,
                SourceProjectId = sourceProjectId,
                Status = MinProjectsToActivate <= 1 ? ChecklistItemStatus.Active : ChecklistItemStatus.Pending,
                ProjectCount = 1,
                CreatedAt = now,
                UpdatedAt = now,
                LastSeenAt = now
            };
            _db.AgentChecklistItems.Add(created);
            AddSighting(created, sighted, lesson, sourceKind, sourceProjectId, now);
            items.Add(created);
            byId[created.Id] = created;
            byFingerprint[fingerprint] = created;
            outcome.Added++;
        }

        outcome.Expired = ExpirePending(items, bucket, now);
        Rebalance(items.Where(x => x.DepartmentCode == bucket), now);
        if (bucket != null)
            Rebalance(items.Where(x => x.DepartmentCode == null), now);

        await _db.SaveChangesAsync(cancellationToken);
        return outcome;
    }

    /// <summary>
    /// Khối checklist nạp cho MỘT lượt chat: mục đang dùng của bucket chung + của bucket phòng ban của dự
    /// án (nếu giải được), mục ĐIỂM CAO trước — trần ký tự cắt mất mục nào thì đó là mục ít đáng giữ nhất.
    /// Trả null khi cả hai đều trống — caller bỏ qua system message này như trước.
    /// </summary>
    public async Task<string?> BuildForChatAsync(Agent ba, string? departmentCode, CancellationToken cancellationToken = default)
    {
        var buckets = new List<string?> { null };
        if (!string.IsNullOrWhiteSpace(departmentCode))
            buckets.Add(Normalize(departmentCode));

        var active = await _db.AgentChecklistItems
            .AsNoTracking()
            .Where(x => x.AgentId == ba.Id && buckets.Contains(x.DepartmentCode) && x.Status == ChecklistItemStatus.Active)
            .ToListAsync(cancellationToken);

        var now = DateTime.UtcNow;
        active = active.OrderByDescending(x => Score(x, now)).ThenBy(x => x.CreatedAt).ThenBy(x => x.Id).ToList();

        var parts = new List<string>();

        var common = Render(active.Where(x => x.DepartmentCode == null));
        if (common.Length > 0)
            parts.Add(common);

        if (buckets.Count > 1)
        {
            var lines = Render(active.Where(x => x.DepartmentCode == buckets[1]));
            if (lines.Length > 0)
            {
                // Tiêu đề gọi TÊN phòng ban, không phải mã: "HcP/MFE2" nói với model nhiều hơn "50123".
                // Mã không tra được tên (dữ liệu HR đứt) thì dùng chính mã — vẫn tốt hơn bỏ trống.
                var chart = await _orgChart.GetAsync(cancellationToken);
                var name = chart.Find(buckets[1])?.DisplayName ?? buckets[1];
                parts.Add($"### Riêng cho phòng ban \"{name}\" (đơn vị yêu cầu của dự án hiện tại thuộc phòng này)\n{lines}");
            }
        }

        return parts.Count == 0 ? null : string.Join("\n\n", parts);
    }

    /// <summary>
    /// Điểm của một mục = số dự án đã gặp nó × hệ số phai theo thời gian kể từ lần gặp gần nhất (bán rã
    /// <see cref="ScoreHalfLifeDays"/> ngày). Quyết định mục nào ở lại khi bucket vượt trần và thứ tự nạp
    /// vào prompt. Đẩy ra theo TUỔI (như trước) thì bản diễn đạt lại của một bài học cũ được tính là "mới"
    /// nên ở lại, còn chính bài học gốc — thứ đã được nhiều dự án chứng thực nhất — bị đẩy ra.
    /// </summary>
    public static double Score(AgentChecklistItem item, DateTime now)
    {
        var idleDays = Math.Max(0, (now - item.LastSeenAt).TotalDays);
        return Math.Max(1, item.ProjectCount) * Math.Pow(0.5, idleDays / ScoreHalfLifeDays);
    }

    /// <summary>
    /// Đưa các mục ĐANG DÙNG của một bucket về trong trần: mục điểm thấp nhất chuyển
    /// <see cref="ChecklistItemStatus.DisabledByOverflow"/>. Không đụng mục người dùng đã tự tắt (chúng đã ở
    /// ngoài prompt) và không xóa gì — trang quản trị vẫn thấy, bật lại được. Hòa điểm thì mục cũ hơn ra
    /// trước, giữ đúng hành vi cũ khi mọi mục đều mới gặp một lần.
    /// </summary>
    public static void Rebalance(IEnumerable<AgentChecklistItem> bucketItems, DateTime now)
    {
        var active = bucketItems
            .Where(x => x.Status == ChecklistItemStatus.Active)
            .OrderBy(x => Score(x, now))
            .ThenBy(x => x.CreatedAt)
            .ThenBy(x => x.Id)
            .ToList();

        for (var i = 0; i < active.Count - MaxActiveItemsPerBucket; i++)
        {
            active[i].Status = ChecklistItemStatus.DisabledByOverflow;
            active[i].UpdatedAt = now;
        }
    }

    /// <summary>
    /// Nạp các mục của bucket (và bucket chung nếu cần) ĐỂ GHI. Bỏ track mọi mục/lần gặp DbContext này đang
    /// giữ từ trước: cùng một scope có thể chạy nhiều vòng harvest liên tiếp, và EF trả lại instance đã track
    /// với giá trị CŨ thay vì giá trị một vòng song song vừa ghi.
    /// </summary>
    internal async Task<List<AgentChecklistItem>> LoadFreshAsync(Guid agentId, string? bucket, bool includeCommon, CancellationToken cancellationToken)
    {
        foreach (var entry in _db.ChangeTracker.Entries<AgentChecklistItem>().Where(e => e.State == EntityState.Unchanged).ToList())
            entry.State = EntityState.Detached;
        foreach (var entry in _db.ChangeTracker.Entries<AgentChecklistSighting>().Where(e => e.State == EntityState.Unchanged).ToList())
            entry.State = EntityState.Detached;

        return await _db.AgentChecklistItems
            .Where(x => x.AgentId == agentId && (x.DepartmentCode == bucket || (includeCommon && x.DepartmentCode == null)))
            .ToListAsync(cancellationToken);
    }

    /// <summary>Mục giữ lại cuối chuỗi gộp (mục đã gộp trỏ tới mục khác, có thể nhiều bậc). Chuỗi đứt ⇒ dừng ở mục cuối còn thấy.</summary>
    internal static AgentChecklistItem FollowMerge(AgentChecklistItem item, IReadOnlyDictionary<Guid, AgentChecklistItem> byId)
    {
        var current = item;
        for (var hop = 0; hop < 10 && current.Status == ChecklistItemStatus.Merged && current.MergedIntoId is Guid next; hop++)
        {
            if (!byId.TryGetValue(next, out var target))
                break;
            current = target;
        }
        return current;
    }

    // Các mục mà DỰ ÁN NÀY đã từng gặp — gặp lại lần nữa (vd. cùng khoảng trống ở ghi chú Brief rồi ở ghi
    // chú POC của cùng dự án) không được tính là một dự án nữa.
    private async Task<HashSet<Guid>> LoadSightedAsync(List<AgentChecklistItem> items, Guid? projectId, CancellationToken cancellationToken)
    {
        if (projectId == null || items.Count == 0)
            return new HashSet<Guid>();
        var ids = items.Select(x => x.Id).ToList();
        var sighted = await _db.AgentChecklistSightings
            .Where(s => s.ProjectId == projectId && ids.Contains(s.ItemId))
            .Select(s => s.ItemId)
            .ToListAsync(cancellationToken);
        return sighted.ToHashSet();
    }

    private void Reinforce(AgentChecklistItem target, HashSet<Guid> sighted, ChecklistLesson lesson, ChecklistItemSource sourceKind, Guid? projectId, DateTime now)
    {
        if (projectId == null || !sighted.Contains(target.Id))
        {
            AddSighting(target, sighted, lesson, sourceKind, projectId, now);
            target.ProjectCount = Math.Max(1, target.ProjectCount) + 1;
        }

        target.LastSeenAt = now;
        target.UpdatedAt = now;

        switch (target.Status)
        {
            case ChecklistItemStatus.Pending when target.ProjectCount >= MinProjectsToActivate:
            case ChecklistItemStatus.DisabledByOverflow: // quay lại tranh chỗ — Rebalance quyết định theo điểm.
                target.Status = ChecklistItemStatus.Active;
                break;
            case ChecklistItemStatus.Merged: // chuỗi gộp đứt (mục giữ lại đã bị xóa) ⇒ mục này tự đứng lại.
                target.Status = target.ProjectCount >= MinProjectsToActivate ? ChecklistItemStatus.Active : ChecklistItemStatus.Pending;
                target.MergedIntoId = null;
                break;
        }
    }

    private void AddSighting(AgentChecklistItem item, HashSet<Guid> sighted, ChecklistLesson lesson, ChecklistItemSource sourceKind, Guid? projectId, DateTime now)
    {
        _db.AgentChecklistSightings.Add(new AgentChecklistSighting
        {
            ItemId = item.Id,
            ProjectId = projectId,
            SourceKind = sourceKind,
            Evidence = Clamp(Clean(lesson.Evidence), 600),
            SeenAt = now
        });
        sighted.Add(item.Id);
    }

    // Mục chờ quá hạn mà không dự án nào gặp lại ⇒ xóa hẳn (kèm lần gặp, cascade). Chỉ trong bucket đang
    // ghi: mỗi bucket tự dọn khi có harvest ghi vào nó.
    private int ExpirePending(List<AgentChecklistItem> items, string? bucket, DateTime now)
    {
        var cutoff = now.AddDays(-PendingExpiryDays);
        var expired = items
            .Where(x => x.DepartmentCode == bucket && x.Status == ChecklistItemStatus.Pending && x.LastSeenAt < cutoff)
            .ToList();
        foreach (var item in expired)
        {
            _db.AgentChecklistItems.Remove(item);
            items.Remove(item);
        }
        return expired.Count;
    }

    // Nối các mục thành danh sách gạch đầu dòng, dừng TRƯỚC mục làm vượt trần ký tự (không cắt giữa câu).
    private static string Render(IEnumerable<AgentChecklistItem> items)
    {
        var sb = new StringBuilder();
        foreach (var item in items)
        {
            var line = $"- {item.Text}";
            if (sb.Length + line.Length + 1 > MaxCharsPerBucketInPrompt)
                break;
            sb.AppendLine(line);
        }
        return sb.ToString().TrimEnd();
    }

    // Bucket chung dùng NULL thống nhất ở mọi đường (query "không có phòng ban" và query bucket phòng ban
    // dùng chung một cột), nên chuỗi rỗng/space cũng phải quy về null.
    internal static string? Normalize(string? departmentCode) =>
        string.IsNullOrWhiteSpace(departmentCode) ? null : departmentCode.Trim();

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // Model hay trả kèm dấu gạch đầu dòng của định dạng cũ — bỏ để Text là nội dung thuần.
    private static string CleanLine(string? value)
    {
        var text = (value ?? string.Empty).Trim();
        if (text.StartsWith("- ", StringComparison.Ordinal) || text.StartsWith("* ", StringComparison.Ordinal))
            text = text[2..].Trim();
        return text;
    }

    private static string? Clamp(string? value, int max) =>
        value == null || value.Length <= max ? value : value[..max];

    /// <summary>
    /// Khóa so trùng của một mục: bỏ hoa/thường, dấu câu và khoảng trắng thừa. Chỉ bắt được câu gần như
    /// y hệt — trùng Ý (diễn đạt khác) là việc của mã tham chiếu <see cref="ChecklistLesson.Reinforces"/> và
    /// của vòng gộp (<c>ChecklistConsolidationService</c>).
    /// </summary>
    internal static string Fingerprint(string text)
    {
        var sb = new StringBuilder(text.Length);
        var lastWasSpace = true;
        foreach (var c in text.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(c);
                lastWasSpace = false;
            }
            else if (!lastWasSpace)
            {
                sb.Append(' ');
                lastWasSpace = true;
            }
        }
        return sb.ToString().TrimEnd();
    }
}

/// <summary>
/// Ngữ cảnh một vòng harvest: phần chữ gửi model (<see cref="Text"/>) và bảng mã tham chiếu <c>Cn</c> → Id
/// mục, để đọc lại <see cref="ChecklistLesson.Reinforces"/> model trả về. Mã chỉ có nghĩa trong đúng vòng đó.
/// </summary>
public sealed record ChecklistHarvestContext(string Text, IReadOnlyDictionary<string, Guid> Refs)
{
    public static readonly ChecklistHarvestContext Empty = new(string.Empty, new Dictionary<string, Guid>());

    /// <summary>Đọc một mã model trả về — chấp nhận cả dạng <c>[C3]</c>, <c>c3</c>, có khoảng trắng.</summary>
    public bool TryResolve(string? reference, out Guid itemId)
    {
        itemId = Guid.Empty;
        if (string.IsNullOrWhiteSpace(reference))
            return false;
        var code = reference.Trim().Trim('[', ']', '#').Trim();
        return Refs.TryGetValue(code, out itemId);
    }
}

/// <summary>Một vòng harvest đã làm gì với bucket — để log và để test đọc.</summary>
public sealed class ChecklistMergeOutcome
{
    public int Added { get; set; }
    public int Reinforced { get; set; }
    public int Expired { get; set; }
}

/// <summary>
/// Khóa ghi checklist theo AGENT, trong tiến trình. Mọi đường ghi (ba vòng harvest, vòng gộp) đi qua đây
/// để "đọc bucket → quyết định → lưu" không xen kẽ nhau. Khóa chỉ bao vài truy vấn (không bao lời gọi
/// LLM) nên tranh chấp không đáng kể. Trong tiến trình là đủ vì kiến trúc hiện giả định single instance
/// (xem docs/contributing.md) — scale-out thì đây là chỗ phải đổi sang khóa ở DB.
/// </summary>
internal static class ChecklistAgentLock
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, SemaphoreSlim> Locks = new();

    public static async Task<IDisposable> AcquireAsync(Guid agentId, CancellationToken cancellationToken)
    {
        var gate = Locks.GetOrAdd(agentId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        return new Releaser(gate);
    }

    private sealed class Releaser : IDisposable
    {
        private SemaphoreSlim? _gate;
        public Releaser(SemaphoreSlim gate) => _gate = gate;
        public void Dispose() => Interlocked.Exchange(ref _gate, null)?.Release();
    }
}
