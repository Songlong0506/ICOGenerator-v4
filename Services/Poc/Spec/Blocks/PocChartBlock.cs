using System.Text;
using System.Text.Json;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using static ICOGenerator.Services.Poc.Spec.Blocks.PocRenderKit;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>Khối <c>chart</c> — một biểu đồ gom nhóm theo một trường; số liệu do code tính từ dữ liệu mẫu.</summary>
internal sealed class PocChartBlock : PocBlockModule
{
    public override PocBlockInfo Info { get; } = new(PocBlockType.Chart, "Chart")
    {
        FitsSide = true,
        Component = "chart",
        HandoffNamesObject = false,
        Assets = new[] { "scripts/kit-dashboard.js", "styles/kit-dashboard.css" },
        Prompt = "`object`, `chart`: `line|area|bar|hbar|donut`, `groupBy` (trường gom nhóm), `aggregate`, `field`, `title`, `subtitle`, `width` (4/6/8/12). Chọn dạng theo câu hỏi của số liệu: xu hướng theo thời gian → line/area; so sánh vài nhóm → bar; xếp hạng/nhãn dài → hbar; tỷ trọng một tổng (≤ 6 phần) → donut."
    };

    public override string Render(PocRenderKit kit, PocBlock block, UxObject? target, PocScreenContext ctx, string id)
    {
        var section = TakeSection(block, ctx);
        var title = section?.Label ?? (block.Title.Length > 0 ? block.Title : "Chart");
        var obj = kit.Model.Object(block.Object) ?? ctx.Object;
        var type = block.Chart is "line" or "area" or "bar" or "hbar" or "donut" ? block.Chart : "bar";
        object spec;
        if (obj != null && PocSpecModel.Field(obj, block.GroupBy) is { } group)
        {
            var records = kit.Records(obj);
            var labels = group.Type == UxFieldType.Enum && group.Options.Count > 0
                ? group.Options.ToList()
                : records.Select(r => PocSpecModel.Raw(r, group.Name)).Where(v => v.Length > 0).Distinct().OrderBy(v => v, StringComparer.Ordinal).ToList();
            var data = labels.Select(l => kit.Aggregate(obj, new Dictionary<string, string> { [group.Name] = l }, block.Aggregate, block.Field) ?? 0m).ToList();
            if (type == "hbar")
            {
                var ordered = labels.Zip(data).OrderByDescending(p => p.Second).ToList();
                labels = ordered.Select(p => p.First).ToList();
                data = ordered.Select(p => p.Second).ToList();
            }
            spec = new { type, labels, data, source = new { @object = obj.Name, groupBy = group.Name, aggregate = NormalizeAggregate(block.Aggregate), field = block.Field } };
        }
        else
        {
            spec = new { type, labels = Array.Empty<string>(), data = Array.Empty<decimal>() };
        }
        var width = block.Width is 4 or 6 or 8 or 12 ? block.Width : 6;
        kit.Hooks.Add($"'{ctx.Screen.Name}': chart #{id} (redraw with pocChart('#{id}', spec))");
        return "<div class=\"row g-3 mb-3\"><div class=\"col-lg-" + width + "\"><div class=\"card chart-card h-100\"><div class=\"card-body\"><div class=\"chart-head\"><div><h3 class=\"chart-title\">"
               + E(title) + "</h3>" + (block.Subtitle.Length > 0 ? "<p class=\"chart-sub\">" + E(block.Subtitle) + "</p>" : string.Empty)
               + "</div></div><div id=\"" + id + "\" data-chart=\"" + E(JsonSerializer.Serialize(spec)) + "\"></div></div></div></div></div>\n";
    }

    public override void Validate(PocBlockCheck check)
    {
        var block = check.Block;
        var chartObj = check.Object ?? check.Model.Object(check.Screen.Object);
        if (chartObj == null)
        {
            check.Errors.Add($"{check.Where}: a chart needs an 'object'.");
            return;
        }
        if (PocSpecModel.Field(chartObj, block.GroupBy) == null)
            check.Errors.Add($"{check.Where}: groupBy '{block.GroupBy}' is not a field of {chartObj.Name}.");
        check.CheckMetric(chartObj.Name, Array.Empty<string>(), block.Aggregate, block.Field, check.Where);
    }

    public override void WriteHandoff(StringBuilder sb, PocRenderedBlock block, UxObject? target)
    {
        var source = block.Source;
        sb.Append("  - ").Append(source.Chart.Length > 0 ? source.Chart : "bar").Append(" chart of ")
          .Append(PocHandoffText.Metric(source.Aggregate, source.Field, source.Object.Length > 0 ? source.Object : block.Object, new Dictionary<string, string>()))
          .Append(source.GroupBy.Length > 0 ? " by " + source.GroupBy : string.Empty).AppendLine(".");
    }
}
