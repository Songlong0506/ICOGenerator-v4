using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Localization;
using ICOGenerator.Services.Requirements;
using Microsoft.EntityFrameworkCore;
using static ICOGenerator.Services.Requirements.RequirementText;
using ICOGenerator.Services.Requirements.Maps;
using ICOGenerator.Services.Requirements.Ux;

namespace ICOGenerator.Application.Requirements;

/// <summary>Một vai trên tab "Trực quan": tên như bảng luồng/bản thiết kế ghi, chữ viết tắt cho vòng tròn, và
/// chỉ số màu (<c>-1</c> = "Hệ thống" — bước ứng dụng tự làm, tô xám).</summary>
public record BriefVisualRole(string Name, string Initials, int ColorIndex);

public record BriefVisualAction(string Label, bool Primary);

/// <param name="Id">ID màn trong ảnh chụp — khoá mà ô «Dạng màn» gửi về khi người dùng đổi dạng.</param>
/// <param name="PatternOptions">Các dạng màn này đổi sang được, dạng hiện tại đứng đầu
/// (<see cref="UxScreenPatterns.Options"/>); một phần tử ⇒ không có ô chọn.</param>
public record BriefVisualScreen(
    string Id,
    string Name,
    string Pattern,
    string Purpose,
    IReadOnlyList<BriefVisualRole> Audience,
    IReadOnlyList<BriefVisualAction> Actions,
    int FlowCount,
    IReadOnlyList<string> PatternOptions);

/// <summary><paramref name="ScreenIndex"/> = vị trí màn (trong <see cref="BriefVisualVm.Screens"/>) nơi bước được
/// làm; <c>-1</c> khi bước làm ngoài phần mềm, do hệ thống tự làm mà không có màn, hoặc chưa tác vụ nào nhận.</summary>
public record BriefVisualStep(
    int Number,
    BriefVisualRole Actor,
    string Action,
    string Outcome,
    bool OutsideSoftware,
    int ScreenIndex);

public record BriefVisualFlow(
    string Name,
    bool IsException,
    string Trigger,
    IReadOnlyList<BriefVisualStep> Steps,
    IReadOnlyList<int> Journey);

/// <summary>Một đối tượng nghiệp vụ trên mục «Dữ liệu» của tab "Trực quan": các trường theo thứ tự form.</summary>
public record BriefVisualObject(string Name, string Description, bool IsCatalog, IReadOnlyList<UxField> Fields);

/// <summary>Dữ liệu của tab "Trực quan" trong popup Product Brief — xem <see cref="GetBriefVisualQuery"/>.</summary>
public record BriefVisualVm(
    IReadOnlyList<BriefVisualRole> Roles,
    IReadOnlyList<BriefVisualScreen> Screens,
    IReadOnlyList<BriefVisualFlow> Flows,
    IReadOnlyList<BriefVisualObject> Objects)
{
    public bool IsEmpty => Screens.Count == 0 && Flows.Count == 0 && Objects.Count == 0;
}

/// <summary>
/// Tab "Trực quan" của popup Product Brief: hai mục «Các màn hình chính» và «Luồng sử dụng điển hình» vẽ thành thẻ
/// màn hình và timeline từng bước, cùng mục «Dữ liệu» — các trường của từng đối tượng (<see cref="UxObject.Fields"/>).
///
/// <para>
/// <b>Chỉ là cách HIỂN THỊ, không phải tài liệu thứ hai.</b> Nội dung Brief (Markdown) giữ nguyên — đó là thứ AI
/// Design Spec, vòng tự soát, chế độ yêu cầu thay đổi và <c>SpecBriefParityChecker</c> đọc. Tab này dựng lại từ
/// đúng hai nguồn mà lượt soạn đã kể thành văn: bản thiết kế UX (màn hình) và bảng luồng (luồng), ở dạng ẢNH CHỤP
/// lưu kèm từng bản Brief (<c>ProjectDocument.UxBlueprintSnapshot</c> / <c>FlowMapSnapshot</c>) để bản V{n} mở
/// lại sau này vẫn khớp chữ của nó. Bước luồng ↔ màn hình nối bằng đúng phép nối của hành trình UX
/// (<see cref="UxJourneyAnalyzer.TaskFor"/> → <see cref="UxJourneyAnalyzer.ScreenFor"/>).
/// </para>
/// </summary>
public class GetBriefVisualQuery
{
    // Số màu vai có trong requirements.css (.bv-role-0 … .bv-role-5) — hết thì quay vòng.
    public const int RoleColorCount = 6;

    // Thẻ màn hình chỉ cần cho người đọc thấy màn làm được gì — danh sách nút đầy đủ nằm ở bản demo.
    public const int MaxActionsPerScreen = 6;

    private readonly AppDbContext _db;

    public GetBriefVisualQuery(AppDbContext db) => _db = db;

    /// <summary>null khi tài liệu không tồn tại hoặc không có ảnh chụp nào (bản soạn trước khi có tab này).</summary>
    public async Task<BriefVisualVm?> ExecuteAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        var doc = await _db.ProjectDocuments
            .AsNoTracking()
            .Where(d => d.Id == documentId)
            .Select(d => new { d.FlowMapSnapshot, d.UxBlueprintSnapshot })
            .FirstOrDefaultAsync(cancellationToken);
        if (doc == null)
            return null;

        var vm = Build(doc.FlowMapSnapshot, doc.UxBlueprintSnapshot);
        return vm.IsEmpty ? null : vm;
    }

    public static BriefVisualVm Build(string? flowMapJson, string? uxBlueprintJson)
    {
        var blueprint = UxBlueprintBuilder.Parse(uxBlueprintJson);
        var flows = FlowMapBuilder.Parse(flowMapJson);

        var roles = new List<BriefVisualRole>();
        BriefVisualRole Role(string? raw)
        {
            var name = OneLine(raw);
            if (name.Length == 0)
                name = SystemActorName();
            var existing = roles.FirstOrDefault(r => Normalize(r.Name) == Normalize(name));
            if (existing != null)
                return existing;
            var color = UxRoles.IsSystem(name) ? -1 : roles.Count(r => r.ColorIndex >= 0) % RoleColorCount;
            var role = new BriefVisualRole(name, Initials(name), color);
            roles.Add(role);
            return role;
        }

        // Vai đăng ký theo thứ tự gặp trong LUỒNG trước, rồi mới tới người dùng của màn: màu của một vai là màu
        // người đọc thấy đầu tiên ở timeline, và vai khởi xướng luồng chính đầu tiên luôn là màu thứ nhất.
        foreach (var flow in flows)
            foreach (var step in flow.Steps)
                Role(step.Actor.Length > 0 ? step.Actor : flow.Role);

        var screenIndex = blueprint.Screens
            .Select((s, i) => (s.Name, i))
            .GroupBy(x => x.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().i, StringComparer.Ordinal);

        var flowCounts = new int[blueprint.Screens.Count];
        var visualFlows = new List<BriefVisualFlow>();
        foreach (var flow in flows)
        {
            var steps = new List<BriefVisualStep>();
            foreach (var step in flow.Steps.Where(s => !string.IsNullOrWhiteSpace(s.Action)))
            {
                var actorName = step.Actor.Length > 0 ? step.Actor : flow.Role;
                var index = -1;
                if (!step.OutsideSoftware && blueprint.Screens.Count > 0)
                {
                    var task = UxJourneyAnalyzer.TaskFor(blueprint, step.Action, actorName, flow.Name);
                    var screen = task == null ? null : UxJourneyAnalyzer.ScreenFor(blueprint, task, actorName).Screen;
                    if (screen != null && screenIndex.TryGetValue(screen.Name, out var found))
                        index = found;
                }
                steps.Add(new BriefVisualStep(steps.Count + 1, Role(actorName), OneLine(step.Action),
                    OneLine(step.Outcome), step.OutsideSoftware, index));
            }
            if (steps.Count == 0)
                continue;

            var journey = steps.Where(s => s.ScreenIndex >= 0).Select(s => s.ScreenIndex).Distinct().ToList();
            foreach (var i in journey)
                flowCounts[i]++;

            var isException = FlowKind.Normalize(flow.Kind) == FlowKind.Exception;
            visualFlows.Add(new BriefVisualFlow(OneLine(flow.Name), isException,
                isException ? OneLine(flow.Trigger) : string.Empty, steps, journey));
        }

        var screens = blueprint.Screens.Select((s, i) => new BriefVisualScreen(
                s.Id,
                s.Name,
                UxBlueprintBuilder.NormalizePattern(s.Pattern),
                OneLine(s.Purpose),
                s.Audience.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => Role(a)).Distinct().ToList(),
                s.Actions
                    .Where(a => !string.IsNullOrWhiteSpace(a.Label))
                    .OrderBy(a => a.Prominence == UxProminence.Primary ? 0 : a.Prominence == UxProminence.Overflow ? 2 : 1)
                    .Select(a => new BriefVisualAction(OneLine(a.Label), a.Prominence == UxProminence.Primary))
                    .DistinctBy(a => Normalize(a.Label))
                    .Take(MaxActionsPerScreen)
                    .ToList(),
                flowCounts[i],
                s.Id.Length > 0 ? UxScreenPatterns.Options(blueprint, s) : new[] { UxBlueprintBuilder.NormalizePattern(s.Pattern) }))
            .ToList();

        // Mục «Dữ liệu»: chỉ đối tượng ĐÃ có trường (bản chụp trước khi có lượt mô hình dữ liệu thì mục này rỗng).
        var objects = blueprint.Objects
            .Where(o => o.Fields.Count > 0)
            .Select(o => new BriefVisualObject(o.Name, OneLine(o.Description), o.IsCatalog, o.Fields))
            .ToList();

        return new BriefVisualVm(roles, screens, visualFlows, objects);
    }

    // Bước không ghi ai làm (luồng do hệ thống tự chạy): gọi bằng cách gọi đầu tiên của `Cues.SystemActor` theo
    // ngôn ngữ đang dùng ("Hệ thống").
    private static string SystemActorName()
    {
        var first = LocList.Split(Loc.T("Cues.SystemActor")).FirstOrDefault() ?? "System";
        return char.ToUpperInvariant(first[0]) + first[1..];
    }

    /// <summary>Chữ viết tắt trong vòng tròn của một vai: chữ đầu của hai từ đầu ("Nhân viên" → "NV"), một từ thì
    /// hai chữ đầu ("Admin" → "AD").</summary>
    public static string Initials(string name)
    {
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(w => char.IsLetterOrDigit(w[0]))
            .ToList();
        var initials = words.Count switch
        {
            0 => "?",
            1 => new string(words[0].Where(char.IsLetterOrDigit).Take(2).ToArray()),
            _ => string.Concat(words.Take(2).Select(w => w[0]))
        };
        return initials.ToUpperInvariant();
    }
}
