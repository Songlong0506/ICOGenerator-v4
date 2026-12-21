using System.Text;
using System.Text.Json;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using static ICOGenerator.Services.Poc.Spec.Blocks.PocRenderKit;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>Khối <c>kpis</c> — hàng thẻ số; con số do code tính từ dữ liệu mẫu, không bao giờ do model ghi.</summary>
internal sealed class PocKpisBlock : PocBlockModule
{
    public override PocBlockInfo Info { get; } = new(PocBlockType.Kpis, "KPI cards")
    {
        FitsSide = true,
        Component = "kpis",
        HandoffNamesObject = false,
        Assets = new[] { "scripts/kit-dashboard.js", "styles/kit-dashboard.css" },
        Prompt = "`items`: `[ { \"label\", \"icon\", \"tone\": \"good|warn|bad\", \"object\", \"where\": { \"<Field>\": \"<giá trị>\" }, \"aggregate\": \"count|sum|avg\", \"field\": \"<trường số cho sum/avg>\", \"suffix\": \"%\", \"target\": 85, \"better\": \"higher|lower\" } ]`. Con số do CODE tính từ `data` — không bao giờ tự ghi số. Chỉ số có MỤC TIÊU nghiệp vụ (OEE 85%, phế phẩm ≤ 2%, thời gian phản hồi ≤ 5 phút) PHẢI khai `target` (+ `better: \"lower\"` khi càng thấp càng tốt): thẻ hiện \"Target …\", thanh tiến tới mục tiêu và tự tô đỏ/vàng/xanh theo số thật — `tone` khi đó bị bỏ qua."
    };

    public override string Render(PocRenderKit kit, PocBlock block, UxObject? target, PocScreenContext ctx, string id)
    {
        var sb = new StringBuilder("<div class=\"kpi-grid\" id=\"").Append(id).Append("\">");
        var n = 0;
        foreach (var kpi in block.Items)
        {
            var obj = kit.Model.Object(kpi.Object);
            var value = obj == null ? null : kit.Aggregate(obj, kpi.Where, kpi.Aggregate, kpi.Field);
            var lower = IsLowerBetter(kpi.Better);
            var toneName = kpi.Target is { } goal ? GoalTone(value ?? 0, goal, lower) : kpi.Tone;
            var tone = toneName is "good" or "warn" or "bad" ? " is-" + toneName : string.Empty;
            var metric = JsonSerializer.Serialize(new
            {
                @object = kpi.Object, where = kpi.Where, aggregate = NormalizeAggregate(kpi.Aggregate), field = kpi.Field, suffix = kpi.Suffix,
                target = kpi.Target, better = lower ? "lower" : "higher"
            });
            sb.Append("<div class=\"kpi").Append(kpi.Target != null ? " has-target" + tone : string.Empty).Append("\"><div class=\"kpi-top\"><span class=\"kpi-label\">").Append(E(kpi.Label)).Append("</span><span class=\"kpi-icon").Append(tone)
              .Append("\"><i class=\"bi bi-").Append(Icon(kpi.Icon, "bar-chart")).Append("\"></i></span></div><div class=\"kpi-value\" id=\"").Append(id).Append('-').Append(++n)
              .Append("\" data-poc-metric=\"").Append(E(metric)).Append("\">").Append(E(FormatNumber(value) + kpi.Suffix)).Append("</div>");
            if (kpi.Target is { } t)
            {
                var (fill, mark) = Bullet(value ?? 0, t);
                sb.Append("<div class=\"kpi-goal\"><div class=\"kpi-bullet\" aria-hidden=\"true\"><span class=\"kpi-bullet-fill\" style=\"width:").Append(fill).Append("%\"></span><span class=\"kpi-bullet-mark\" style=\"left:")
                  .Append(mark).Append("%\"></span></div><span class=\"kpi-target\">Target ").Append(lower ? "≤ " : string.Empty).Append(E(FormatNumber(t) + kpi.Suffix)).Append("</span></div>");
            }
            sb.Append("</div>");
        }
        sb.Append("</div>\n");
        return sb.ToString();
    }

    internal static bool IsLowerBetter(string? better) => (better ?? string.Empty).Trim().Equals("lower", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Màu của chỉ số có mục tiêu — <c>runtime.js</c> (<c>rtGoalTone</c>) tính y hệt: đạt ⇒ good; hụt không quá 10% mục
    /// tiêu ⇒ warn; còn lại ⇒ bad. "Càng thấp càng tốt" thì ngược chiều.
    /// </summary>
    internal static string GoalTone(decimal value, decimal target, bool lower)
    {
        if (lower)
            return value <= target ? "good" : value <= target * 1.1m ? "warn" : "bad";
        return value >= target ? "good" : value >= target * 0.9m ? "warn" : "bad";
    }

    /// <summary>Thanh bullet: thang = 115% của số lớn hơn giữa giá trị và mục tiêu; trả % bề rộng của phần tô và vị trí vạch mục tiêu.</summary>
    internal static (string Fill, string Mark) Bullet(decimal value, decimal target)
    {
        var scale = Math.Max(Math.Max(value, target), 0.0001m) * 1.15m;
        string Pct(decimal v) => Math.Round(Math.Clamp(v / scale * 100m, 0m, 100m), 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return (Pct(Math.Max(0, value)), Pct(target));
    }

    public override void Validate(PocBlockCheck check)
    {
        if (check.Block.Items.Count == 0)
            check.Errors.Add($"{check.Where}: a kpis block needs 'items'.");
        foreach (var kpi in check.Block.Items)
            check.CheckMetric(kpi.Object, kpi.Where.Keys, kpi.Aggregate, kpi.Field, $"{check.Where} kpi '{kpi.Label}'");
    }

    public override void WriteHandoff(StringBuilder sb, PocRenderedBlock block, UxObject? target)
    {
        foreach (var kpi in block.Source.Items)
            sb.Append("  - \"").Append(kpi.Label).Append("\": ").AppendLine(PocHandoffText.Metric(kpi.Aggregate, kpi.Field, kpi.Object, kpi.Where) + (kpi.Suffix.Length > 0 ? " (unit \"" + kpi.Suffix.Trim() + "\")" : string.Empty)
                + (kpi.Target is { } t ? $"; target {(IsLowerBetter(kpi.Better) ? "≤ " : "≥ ")}{FormatNumber(t)}{kpi.Suffix} — green when met, amber within 10%, red otherwise" : string.Empty));
    }
}
