using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ICOGenerator.Contracts.Requirements;
using static ICOGenerator.Services.Common.TextClip;
using static ICOGenerator.Services.Requirements.RequirementText;

namespace ICOGenerator.Services.Requirements;

/// <summary>
/// Dựng và chuẩn hoá "bảng luồng nghiệp vụ" — các luồng của ứng dụng theo vai trò, mỗi luồng là một chuỗi
/// bước (xem <see cref="FlowMapRow"/>). BA ráp bảng này từ hội thoại ở bước "Write Requirement"
/// (<see cref="FlowMapDraftService"/>); người dùng không rà nó.
///
/// <para>
/// Chốt chặn TẤT ĐỊNH trên lời model, vá bốn đường hỏng:
/// </para>
/// <list type="bullet">
///   <item><b>Luồng không có ngoại lệ nào.</b> Model luôn có xu hướng chỉ vẽ đường đi thuận — đó là thứ
///   người dùng kể, và cũng là thứ dễ viết. Nhưng chuẩn <c>[RÕ]</c> của nhóm «Luồng ngoại lệ» đòi một tình
///   huống hỏng cụ thể kèm cách xử lý, nên một bảng toàn luồng chính là bảng bỏ trống đúng nửa đắt nhất.
///   <see cref="Build"/> vì vậy CẮT bớt luồng chính khi vượt trần nhưng không bao giờ cắt ngoại lệ trước.</item>
///   <item><b>Bước không có ai làm.</b> Một bước thiếu <c>actor</c> đọc lên như một sự kiện tự xảy ra, và
///   phần "ai làm bước nào" — thứ quyết định cả phân quyền lẫn thông báo — biến mất mà không ai thấy.
///   Bước thiếu vai được gán về vai chủ luồng.</item>
///   <item><b>Luồng một bước.</b> Một "luồng" chỉ có một bước không phải luồng mà là một câu mô tả; nó
///   không thành được chuyển trạng thái nào. Bị loại.</item>
///   <item><b>Ráp lại làm mất quyết định của lượt thiết kế.</b> Cờ "làm ngoài phần mềm" do lượt danh mục tác vụ
///   đặt lên bước đã lưu; lượt ráp lại sinh bảng mới từ đầu nên <see cref="Build"/> chép cờ sang bước giữ
///   nguyên chữ (<see cref="CarryOver"/>) — không thì mỗi lần ráp lại là một lần lượt thiết kế phải quyết lại
///   đúng điều nó đã quyết.</item>
/// </list>
/// </summary>
public static class FlowMapBuilder
{
    /// <summary>
    /// Trần số luồng. Chọn theo dự án nghiệp vụ lớn thật (CMMS nhà máy: sửa chữa + bảo trì định kỳ + kho):
    /// trần thấp hơn buộc BA bỏ hẳn một nghiệp vụ lõi khỏi bảng.
    /// </summary>
    public const int MaxFlows = 10;

    /// <summary>Trần số luồng NGOẠI LỆ trong <see cref="MaxFlows"/>. Prompt xin 1–2 mỗi nghiệp vụ.</summary>
    public const int MaxExceptionFlows = 4;

    /// <summary>Trần số bước một luồng. Dài hơn là bản mô tả thao tác chứ không còn là luồng nghiệp vụ.</summary>
    public const int MaxStepsPerFlow = 10;

    /// <summary>Ít hơn ngần này bước thì không phải một luồng — xem ghi chú class.</summary>
    public const int MinStepsPerFlow = 2;

    private const int MaxTextChars = 200;

    private static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// Không escape non-ASCII: bảng toàn tiếng Việt, mà mặc định của System.Text.Json biến mỗi chữ có dấu
    /// thành <c>\uXXXX</c> — cột phình gấp vài lần và đọc DB/log không ra chữ. Agent không đọc cột thô
    /// (đi qua <see cref="RenderBlock"/>), nên đây là chuyện dung lượng và người đọc, không phải
    /// prompt.
    /// </summary>
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>
    /// Đường ghi DUY NHẤT của bảng luồng ra chuỗi lưu trữ (<c>Project.FlowMap</c>) — mọi nơi ghi đi qua đây
    /// để không chỗ nào quay lại escape.
    /// </summary>
    public static string Serialize(IEnumerable<FlowMapRow> rows) => JsonSerializer.Serialize(rows, WriteOptions);

    /// <summary>
    /// Bảng cuối cùng từ lời model của lượt ráp luồng: bỏ luồng rỗng/một bước/trùng tên, kéo <c>kind</c> về hai
    /// giá trị hợp lệ, gán vai chủ luồng cho bước thiếu vai, xếp luồng CHÍNH trước, ngoại lệ sau, rồi chép cờ "làm
    /// ngoài phần mềm" từ bảng đang lưu (<paramref name="previous"/>) sang bước giữ nguyên chữ. Trả rỗng khi
    /// không đề xuất nào dùng được — caller không ghi gì.
    /// </summary>
    public static List<FlowMapRow> Build(IEnumerable<FlowDraftRow>? proposed, IReadOnlyList<FlowMapRow>? previous = null)
    {
        var happy = new List<FlowMapRow>();
        var exceptions = new List<FlowMapRow>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in proposed ?? Enumerable.Empty<FlowDraftRow>())
        {
            if (row == null || string.IsNullOrWhiteSpace(row.Name))
                continue;

            var name = Clip(row.Name.Trim(), MaxTextChars);
            if (!seen.Add(Normalize(name)))
                continue;

            var role = Clip((row.Role ?? string.Empty).Trim(), MaxTextChars);
            var steps = NormalizeSteps(row.Steps, role);
            if (steps.Count < MinStepsPerFlow)
                continue;

            var kind = FlowKind.Normalize(row.Kind);
            var built = new FlowMapRow
            {
                Name = name,
                Kind = kind,
                Role = role,
                // Điều kiện kích hoạt chỉ có nghĩa với ngoại lệ; luồng chính không có điều kiện nào ngoài chính
                // việc người dùng bắt đầu nó.
                Trigger = kind == FlowKind.Exception ? Clip((row.Trigger ?? string.Empty).Trim(), MaxTextChars) : string.Empty,
                Steps = steps
            };

            if (kind == FlowKind.Exception)
            {
                if (exceptions.Count < MaxExceptionFlows)
                    exceptions.Add(built);
            }
            else
            {
                happy.Add(built);
            }
        }

        if (happy.Count == 0 && exceptions.Count == 0)
            return new List<FlowMapRow>();

        // Cắt ở trần TỔNG nhưng luôn giữ chỗ cho ngoại lệ: cắt tuần tự sẽ luôn cắt đúng phần cuối bảng, mà
        // ngoại lệ theo prompt nằm sau luồng chính — tức phần khó lấy nhất của cả buổi bị vứt đầu tiên.
        var roomForHappy = Math.Max(1, MaxFlows - exceptions.Count);
        var result = happy.Take(roomForHappy).ToList();
        result.AddRange(exceptions);

        CarryOver(result, previous);
        return result;
    }

    /// <summary>
    /// Chép cờ "làm ngoài phần mềm" (cùng lý do) từ bảng cũ sang bước có CÙNG chữ hành động ở bảng mới. Khớp
    /// nguyên văn (cắt khoảng trắng, không phân biệt hoa thường) — cùng phép khớp mà
    /// <see cref="MarkOutsideSoftware"/> dùng để đặt cờ. Bước đổi chữ thì mất cờ, và đó là đúng: bước đã đổi thì
    /// lượt danh mục tác vụ kế tiếp phải xét lại nó.
    /// </summary>
    private static void CarryOver(List<FlowMapRow> rows, IReadOnlyList<FlowMapRow>? previous)
    {
        if (previous == null || previous.Count == 0)
            return;

        var outside = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in previous.SelectMany(r => r.Steps).Where(s => s.OutsideSoftware))
            outside.TryAdd(step.Action.Trim(), step.OutsideReason);

        foreach (var step in rows.SelectMany(r => r.Steps))
        {
            if (!outside.TryGetValue(step.Action.Trim(), out var reason))
                continue;
            step.OutsideSoftware = true;
            step.OutsideReason = reason;
        }
    }

    /// <summary>
    /// Đọc JSON bảng luồng đã lưu. null/rỗng/hỏng ⇒ mảng rỗng.
    ///
    /// <para>
    /// Bảng lưu từ thời luồng còn được bày cho người dùng chốt có thể mang bước <c>"included": false</c> — bước
    /// người dùng đã bấm × bỏ. Bước đó bị lọc NGAY Ở ĐÂY, nên không tầng nào phía sau còn phải biết tới cờ ấy.
    /// </para>
    /// </summary>
    public static List<FlowMapRow> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new List<FlowMapRow>();

        try
        {
            if (JsonNode.Parse(json) is not JsonArray array)
                return new List<FlowMapRow>();
            DropRejectedSteps(array);

            var rows = array.Deserialize<List<FlowMapRow>>(ReadOptions) ?? new List<FlowMapRow>();
            return rows
                .Where(r => r != null && !string.IsNullOrWhiteSpace(r.Name) && r.Steps is { Count: > 0 })
                .ToList();
        }
        catch
        {
            return new List<FlowMapRow>();
        }
    }

    private static void DropRejectedSteps(JsonArray rows)
    {
        foreach (var row in rows.OfType<JsonObject>())
        {
            if ((row["steps"] ?? row["Steps"]) is not JsonArray steps)
                continue;
            for (var i = steps.Count - 1; i >= 0; i--)
            {
                if (steps[i] is JsonObject step
                    && (step["included"] ?? step["Included"]) is JsonValue flag
                    && flag.TryGetValue<bool>(out var included)
                    && !included)
                    steps.RemoveAt(i);
            }
        }
    }

    /// <summary>Dự án này đã có bảng luồng chưa.</summary>
    public static bool IsDrafted(string? json) => Parse(json).Count > 0;

    /// <summary>
    /// Các bước mà ỨNG DỤNG phải làm, phẳng thành danh sách hành động — nguyên liệu của phép kiểm "tác vụ nào
    /// phụ trách bước nào" của bản thiết kế UX (<see cref="UxInventoryBuilder.UncoveredSteps"/>). Bước BA đã xác
    /// định là làm ngoài phần mềm (<see cref="FlowMapStep.OutsideSoftware"/>) không nằm trong danh sách: đòi một
    /// tác vụ phụ trách nó là đòi dựng một màn hình cho việc không diễn ra trên màn hình nào.
    /// </summary>
    public static List<string> AppActions(string? json)
        => Parse(json)
            .SelectMany(r => r.Steps)
            .Where(s => !s.OutsideSoftware && !string.IsNullOrWhiteSpace(s.Action))
            .Select(s => s.Action.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// Ghi quyết định "làm ngoài phần mềm" của lượt danh mục tác vụ lên bảng luồng đã lưu. Khớp NGUYÊN VĂN hành
    /// động (đã cắt khoảng trắng, không phân biệt hoa thường): danh sách đưa vào là chữ của chính bảng này
    /// (<see cref="UxInventoryBuilder.ResolveOutside"/> đã kéo lời model về đó). Trả null khi không
    /// bước nào đổi — caller khỏi ghi đè cột bằng đúng nội dung cũ.
    /// </summary>
    public static string? MarkOutsideSoftware(string? json, IEnumerable<UxOutsideStep> outside)
    {
        var reasons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in outside)
        {
            var action = (item.Step ?? string.Empty).Trim();
            if (action.Length > 0)
                reasons[action] = Clip((item.Reason ?? string.Empty).Trim(), MaxTextChars);
        }

        var rows = Parse(json);
        var changed = false;
        foreach (var step in rows.SelectMany(r => r.Steps))
        {
            if (step.OutsideSoftware || !reasons.TryGetValue(step.Action.Trim(), out var reason))
                continue;

            step.OutsideSoftware = true;
            step.OutsideReason = reason;
            changed = true;
        }

        return changed ? Serialize(rows) : null;
    }

    /// <summary>
    /// Các luồng dạng chữ cho mọi tầng đọc: lượt chat sau "Write Requirement", lượt soạn bảng phân quyền, lượt soạn
    /// Product Brief, prompt sinh AI Design Spec và lượt ráp lại chính bảng này. KHÔNG kèm dòng tiêu đề: mỗi tầng tự
    /// nói bảng này là gì với nó (với lượt chat: bản hiểu của BA, KHÔNG phải lời người dùng). Trả null khi chưa có
    /// bảng.
    /// </summary>
    public static string? RenderBlock(string? json)
    {
        var rows = Parse(json);
        if (rows.Count == 0)
            return null;

        var sb = new StringBuilder();
        sb.AppendLine("Mỗi luồng: tên · loại · vai trò khởi xướng, rồi các bước theo đúng thứ tự (vai: việc ⇒ trạng thái sau bước).");
        if (rows.Any(r => r.Steps.Any(s => s.OutsideSoftware)))
        {
            sb.AppendLine("Bước gắn nhãn [NGOÀI PHẦN MỀM] vẫn là một phần của quy trình nhưng con người làm nó "
                + "bên ngoài ứng dụng: KHÔNG dựng màn hình, chức năng, nút bấm hay thông báo nào cho bước đó.");
        }

        foreach (var row in rows)
        {
            var role = string.IsNullOrWhiteSpace(row.Role) ? string.Empty : $" · vai: {row.Role}";
            var trigger = string.IsNullOrWhiteSpace(row.Trigger) ? string.Empty : $" · kích hoạt khi: {row.Trigger}";
            sb.AppendLine($"* {row.Name} [{FlowKind.Label(row.Kind)}]{role}{trigger}");
            foreach (var step in row.Steps)
                sb.AppendLine("  - " + RenderStep(step));
        }

        return sb.ToString().TrimEnd();
    }

    // ==== chuẩn hoá từng phần ====

    private static string RenderStep(FlowMapStep step)
    {
        var actor = string.IsNullOrWhiteSpace(step.Actor) ? string.Empty : step.Actor.Trim() + ": ";
        var outcome = string.IsNullOrWhiteSpace(step.Outcome) ? string.Empty : $" ⇒ {step.Outcome.Trim()}";
        var outside = !step.OutsideSoftware
            ? string.Empty
            : string.IsNullOrWhiteSpace(step.OutsideReason) ? " [NGOÀI PHẦN MỀM]" : $" [NGOÀI PHẦN MỀM — {step.OutsideReason.Trim()}]";
        return $"{actor}{step.Action.Trim()}{outcome}{outside}";
    }

    private static List<FlowMapStep> NormalizeSteps(IEnumerable<FlowDraftStep>? proposed, string flowRole)
    {
        var result = new List<FlowMapStep>();
        foreach (var step in proposed ?? Enumerable.Empty<FlowDraftStep>())
        {
            if (step == null || string.IsNullOrWhiteSpace(step.Action))
                continue;

            result.Add(new FlowMapStep
            {
                // Bước thiếu vai đọc lên như một sự kiện tự xảy ra, và phần "ai làm bước nào" — thứ quyết
                // định cả phân quyền lẫn thông báo ở các bảng sau — biến mất mà không ai nhìn thấy để hỏi.
                Actor = Clip(string.IsNullOrWhiteSpace(step.Actor) ? flowRole : step.Actor.Trim(), MaxTextChars),
                Action = Clip(step.Action.Trim(), MaxTextChars),
                Outcome = Clip((step.Outcome ?? string.Empty).Trim(), MaxTextChars)
            });

            if (result.Count >= MaxStepsPerFlow)
                break;
        }
        return result;
    }
}
