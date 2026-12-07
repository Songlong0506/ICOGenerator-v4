using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Artifacts;
using static ICOGenerator.Services.Requirements.RequirementText;

namespace ICOGenerator.Services.Requirements;

/// <summary>
/// Tính TẤT ĐỊNH hành trình của từng luồng nghiệp vụ qua bản thiết kế, và bộ chỉ số dùng để so hai bản thiết kế
/// với nhau (golden set, Prompt Evals, trước/sau mỗi lần đổi prompt hay model).
///
/// <para>
/// <b>Vì sao cần đo bằng code.</b> "Thiết kế này tốt hơn" là câu không ai kiểm được nếu chỉ có lời một model
/// chấm. Ba con số dưới đây đo đúng thứ người dùng cảm nhận khi bấm thử bản demo: phải mở bao nhiêu màn để làm
/// xong một việc (<see cref="UxJourney.ScreenSwitches"/>), một loại bản ghi bị rải ra bao nhiêu chỗ
/// (<see cref="UxMetrics.ScreensPerObject"/>), và menu dài tới đâu (<see cref="UxMetrics.MaxTopLevelNavItems"/>).
/// </para>
/// </summary>
public static class UxJourneyAnalyzer
{
    /// <summary>Hành trình của mọi luồng còn bước trong bảng luồng.</summary>
    public static List<UxJourney> Journeys(UxBlueprint blueprint, string? flowMapJson)
    {
        var result = new List<UxJourney>();
        foreach (var flow in FlowMapBuilder.Parse(flowMapJson))
        {
            var steps = flow.Steps.Where(s => s.Included && !string.IsNullOrWhiteSpace(s.Action)).ToList();
            if (steps.Count == 0)
                continue;

            var journey = new UxJourney { Flow = flow.Name.Trim(), Kind = FlowKind.Normalize(flow.Kind) };
            foreach (var step in steps)
            {
                if (step.OutsideSoftware)
                {
                    journey.Steps.Add(new UxJourneyStep { Step = step.Action.Trim(), Actor = step.Actor.Trim(), Outside = true });
                    continue;
                }

                var task = TaskFor(blueprint, step.Action, step.Actor, flow.Name);
                AddStep(journey, blueprint, step.Action, step.Actor, task);

                // Một bước luồng hay gói HAI thao tác nối tiếp ("sửa rồi gửi duyệt lại", "trưởng ca duyệt thay"
                // cả hai bước duyệt): các tác vụ khác của cùng bước, cùng người làm, bắt đầu đúng ở trạng thái tác
                // vụ trước để lại là bước kế của hành trình — thiếu chúng thì kịch bản nghiệm thu dừng giữa luồng.
                // Tác vụ cùng trạng thái đầu là phương án THAY THẾ (duyệt thường / duyệt việc hàn), không nối.
                var used = new HashSet<string>(StringComparer.Ordinal);
                while (task != null && used.Add(task.Id))
                {
                    var previous = task;
                    task = Candidates(blueprint, step.Action)
                        .Where(t => !used.Contains(t.Id) && Follows(previous, t)
                                    && t.Actors.Any(a => Normalize(a) == Normalize(step.Actor)))
                        .OrderByDescending(t => FlowNameScore(t, flow.Name))
                        .FirstOrDefault();
                    if (task != null)
                        AddStep(journey, blueprint, step.Action, step.Actor, task);
                }
            }

            // Thao tác đã được nối vào bước trước mà luồng cũng có bước riêng cho nó ⇒ hai dòng y hệt liền nhau.
            journey.Steps = journey.Steps
                .Where((s, i) => i == 0 || s.Task.Length == 0 || s.Outside
                                 || s.Task != journey.Steps[i - 1].Task || Normalize(s.Actor) != Normalize(journey.Steps[i - 1].Actor))
                .ToList();

            Count(journey, blueprint);
            result.Add(journey);
        }
        return result;
    }

    /// <summary>
    /// Đếm đổi màn và bàn giao. Đổi màn chỉ tính giữa hai bước liên tiếp CỦA CÙNG MỘT người làm (bàn giao sang
    /// vai khác thì dĩ nhiên vai kia mở màn của họ); mở trang chi tiết từ danh sách của cùng đối tượng là đi
    /// SÂU một tầng, không phải đổi chỗ làm việc — không tính.
    /// </summary>
    private static void Count(UxJourney journey, UxBlueprint blueprint)
    {
        UxJourneyStep? previous = null;
        foreach (var step in journey.Steps.Where(s => !s.Outside))
        {
            if (previous != null)
            {
                if (Normalize(previous.Actor) != Normalize(step.Actor))
                    journey.Handoffs++;
                else if (previous.Screen.Length > 0 && step.Screen.Length > 0
                         && previous.Screen != step.Screen
                         && !IsDrilldownPair(blueprint, previous.Screen, step.Screen))
                    journey.ScreenSwitches++;
            }
            previous = step;
        }
    }

    /// <summary>Hai màn là "danh sách ↔ chi tiết" của cùng một đối tượng (một màn mở từ màn kia).</summary>
    public static bool IsDrilldownPair(UxBlueprint blueprint, string a, string b)
    {
        var sa = blueprint.Screens.FirstOrDefault(s => s.Name == a);
        var sb = blueprint.Screens.FirstOrDefault(s => s.Name == b);
        if (sa == null || sb == null || sa.Object.Length == 0 || Normalize(sa.Object) != Normalize(sb.Object))
            return false;
        // Chỉ màn KHÔNG có mục menu mới là "đi sâu" từ màn kia. Một form có mục menu riêng là một chỗ làm việc
        // thứ hai cho cùng bản ghi — đúng thứ phép đếm đổi màn phải bắt.
        return sa.Entry == UxEntry.Drilldown || sb.Entry == UxEntry.Drilldown;
    }

    private static void AddStep(UxJourney journey, UxBlueprint blueprint, string stepText, string actor, UxTask? task)
    {
        var (screen, action) = task == null ? (null, null) : ScreenFor(blueprint, task, actor);
        journey.Steps.Add(new UxJourneyStep
        {
            Step = stepText.Trim(),
            Actor = actor.Trim(),
            Task = task?.Id ?? string.Empty,
            Screen = screen?.Name ?? string.Empty,
            Action = action?.Label ?? string.Empty
        });
    }

    /// <summary>
    /// Tác vụ phụ trách bước luồng: ưu tiên tác vụ mà người làm bước đó là một actor của nó; còn hoà thì tác vụ
    /// có tên gần tên LUỒNG nhất. Lý do: cùng một chữ bước ("EHS duyệt") thường được nhiều tác vụ nhận — duyệt
    /// thường, duyệt việc hàn, duyệt vệ sinh bể — và lấy tác vụ đầu tiên thì hành trình "Giấy phép việc hàn" dẫn
    /// người nghiệm thu tới nút «Approve Permit» vốn không hiện với giấy phép hàn (ca PTW).
    /// </summary>
    public static UxTask? TaskFor(UxBlueprint blueprint, string action, string actor, string? flowName = null)
    {
        var candidates = Candidates(blueprint, action);
        var byActor = candidates.Where(t => t.Actors.Any(a => Normalize(a) == Normalize(actor))).ToList();
        var pool = byActor.Count > 0 ? byActor : candidates;
        if (pool.Count == 0)
            return null;

        // Khớp NGUYÊN VĂN bước luồng đứng trước khớp "chứa nhau" ("Gửi duyệt lại" là bước của tác vụ gửi lại, không
        // phải của tác vụ sửa có bước "Sửa rồi gửi duyệt lại"). Sắp xếp ổn định: hoà điểm thì giữ tác vụ đầu tiên.
        var key = Normalize(action);
        return pool
            .OrderByDescending(t => t.FlowSteps.Any(s => Normalize(s) == key))
            .ThenByDescending(t => FlowNameScore(t, flowName))
            .First();
    }

    private static List<UxTask> Candidates(UxBlueprint blueprint, string action)
    {
        var key = Normalize(action);
        return blueprint.Tasks.Where(t => t.FlowSteps.Any(s =>
        {
            var n = Normalize(s);
            return n.Length > 0 && (n.Contains(key, StringComparison.Ordinal) || key.Contains(n, StringComparison.Ordinal));
        })).ToList();
    }

    // Số từ (> 2 ký tự) tên tác vụ có chung với tên luồng.
    private static int FlowNameScore(UxTask task, string? flowName)
    {
        var flow = Words(flowName);
        return flow.Count == 0 ? 0 : Words(task.Name).Count(flow.Contains);
    }

    private static HashSet<string> Words(string? text) =>
        TextSimilarity.Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length > 2)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// <paramref name="next"/> là thao tác KẾ TIẾP của <paramref name="previous"/> (không phải phương án thay thế):
    /// sửa/tạo xong thì chuyển trạng thái từ chính trạng thái bản ghi đang đứng (sửa đề nghị Rejected → gửi lại),
    /// hoặc chuyển trạng thái tiếp từ trạng thái tác vụ trước vừa đưa tới (duyệt thay bước 1 → duyệt thay bước 2).
    /// </summary>
    private static bool Follows(UxTask previous, UxTask next)
    {
        if (next.Kind != UxTaskKind.Transition)
            return false;
        var from = Normalize(next.FromState);
        if (from.Length == 0)
            return false;

        if (previous.Kind != UxTaskKind.Transition)
        {
            var at = Normalize(previous.ToState).Length > 0 ? previous.ToState : previous.FromState;
            return Normalize(at) == from;
        }

        var to = Normalize(previous.ToState);
        return to.Length > 0 && to != Normalize(previous.FromState) && to == from;
    }

    /// <summary>Màn (và hành động) nơi <paramref name="actor"/> làm tác vụ: ưu tiên màn mà vai đó vào được.</summary>
    public static (UxScreen? Screen, UxAction? Action) ScreenFor(UxBlueprint blueprint, UxTask task, string actor)
    {
        var hosts = blueprint.Screens
            .Select(s => (Screen: s, Action: s.Actions.FirstOrDefault(a => UxBlueprintBuilder.SameId(a.Task, task.Id))))
            .Where(x => x.Action != null)
            .ToList();
        var best = hosts.FirstOrDefault(x => x.Screen.Audience.Any(a => Normalize(a) == Normalize(actor)));
        if (best.Screen == null)
            best = hosts.FirstOrDefault();
        return (best.Screen, best.Action);
    }

    /// <summary>Bộ chỉ số của bản thiết kế (sau khi đã có hành trình và phát hiện của lint).</summary>
    public static UxMetrics Metrics(UxBlueprint blueprint, string? flowMapJson)
    {
        var businessObjects = blueprint.Objects.Where(o => !o.IsCatalog).Select(o => Normalize(o.Name)).ToHashSet();
        var businessScreens = blueprint.Screens.Count(s => s.Object.Length > 0 && businessObjects.Contains(Normalize(s.Object)));
        var objectsWithScreens = blueprint.Screens
            .Where(s => s.Object.Length > 0 && businessObjects.Contains(Normalize(s.Object)))
            .Select(s => Normalize(s.Object)).Distinct().Count();

        var journeys = blueprint.Journeys.Count > 0 ? blueprint.Journeys : Journeys(blueprint, flowMapJson);

        return new UxMetrics
        {
            Objects = blueprint.Objects.Count,
            Tasks = blueprint.Tasks.Count,
            Screens = blueprint.Screens.Count,
            NavScreens = blueprint.Screens.Count(s => s.Entry == UxEntry.Nav),
            ScreensPerObject = objectsWithScreens == 0 ? 0 : Math.Round((double)businessScreens / objectsWithScreens, 2),
            MaxTopLevelNavItems = blueprint.Navigation.Count == 0 ? 0 : blueprint.Navigation.Max(n => n.Items.Count),
            AvgScreenSwitchesPerFlow = journeys.Count == 0 ? 0 : Math.Round(journeys.Average(j => j.ScreenSwitches), 2),
            ThinScreens = blueprint.Findings.Count(f => f.Code == UxLintCode.ThinScreen),
            DuplicateHomes = blueprint.Findings.Count(f => f.Code == UxLintCode.DuplicateHome),
            UnplacedTasks = blueprint.Tasks.Count(t => UxBlueprintBuilder.HomeOf(blueprint, t.Id) == null),
            UncoveredFlowSteps = UxInventoryBuilder.UncoveredSteps(blueprint.Tasks, flowMapJson).Count,
            Errors = blueprint.Findings.Count(f => f.Severity == UxSeverity.Error),
            Warnings = blueprint.Findings.Count(f => f.Severity == UxSeverity.Warning)
        };
    }

    /// <summary>Một dòng tóm tắt chỉ số — cho log và đầu vào của judge ở Prompt Evals.</summary>
    public static string Summary(UxMetrics m)
        => $"{m.Screens} màn hình ({m.NavScreens} trên menu) cho {m.Objects} đối tượng / {m.Tasks} tác vụ · "
           + $"{m.ScreensPerObject:0.##} màn/đối tượng nghiệp vụ · menu dài nhất {m.MaxTopLevelNavItems} mục · "
           + $"đổi màn TB {m.AvgScreenSwitchesPerFlow:0.##}/luồng · màn mỏng {m.ThinScreens} · nhà trùng {m.DuplicateHomes} · "
           + $"tác vụ chưa có chỗ {m.UnplacedTasks} · bước luồng chưa có tác vụ {m.UncoveredFlowSteps} · "
           + $"lỗi {m.Errors} / cảnh báo {m.Warnings}";
}
