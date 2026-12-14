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
        Prompt = "`items`: `[ { \"label\", \"icon\", \"tone\": \"good|warn|bad\", \"object\", \"where\": { \"<Field>\": \"<giá trị>\" }, \"aggregate\": \"count|sum|avg\", \"field\": \"<trường số cho sum/avg>\", \"suffix\": \"%\" } ]`. Con số do CODE tính từ `data` — không bao giờ tự ghi số."
    };

    public override string Render(PocRenderKit kit, PocBlock block, UxObject? target, PocScreenContext ctx, string id)
    {
        var sb = new StringBuilder("<div class=\"kpi-grid\" id=\"").Append(id).Append("\">");
        var n = 0;
        foreach (var kpi in block.Items)
        {
            var obj = kit.Model.Object(kpi.Object);
            var value = obj == null ? null : kit.Aggregate(obj, kpi.Where, kpi.Aggregate, kpi.Field);
            var tone = kpi.Tone is "good" or "warn" or "bad" ? " is-" + kpi.Tone : string.Empty;
            var metric = JsonSerializer.Serialize(new { @object = kpi.Object, where = kpi.Where, aggregate = NormalizeAggregate(kpi.Aggregate), field = kpi.Field, suffix = kpi.Suffix });
            sb.Append("<div class=\"kpi\"><div class=\"kpi-top\"><span class=\"kpi-label\">").Append(E(kpi.Label)).Append("</span><span class=\"kpi-icon").Append(tone)
              .Append("\"><i class=\"bi bi-").Append(Icon(kpi.Icon, "bar-chart")).Append("\"></i></span></div><div class=\"kpi-value\" id=\"").Append(id).Append('-').Append(++n)
              .Append("\" data-poc-metric=\"").Append(E(metric)).Append("\">").Append(E(FormatNumber(value) + kpi.Suffix)).Append("</div></div>");
        }
        sb.Append("</div>\n");
        return sb.ToString();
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
            sb.Append("  - \"").Append(kpi.Label).Append("\": ").AppendLine(PocHandoffText.Metric(kpi.Aggregate, kpi.Field, kpi.Object, kpi.Where) + (kpi.Suffix.Length > 0 ? " (unit \"" + kpi.Suffix.Trim() + "\")" : string.Empty));
    }
}
