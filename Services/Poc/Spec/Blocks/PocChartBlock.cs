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
        Prompt = "`object`, `chart`: `line|area|bar|hbar|donut|pareto|waterfall`, `groupBy` (trường gom nhóm), `aggregate`, `field`, `title`, `subtitle`, `width` (4/6/8/12). Chọn dạng theo câu hỏi của số liệu: xu hướng theo thời gian → line/area; so sánh vài nhóm → bar; xếp hạng/nhãn dài → hbar; tỷ trọng một tổng (≤ 6 phần) → donut; NGUYÊN NHÂN NÀO CHIẾM NHIỀU NHẤT (lý do dừng máy theo phút, lỗi theo số lần, khiếu nại theo loại) → `pareto` (cột xếp giảm dần + đường % lũy kế + vạch 80%); TỔN THẤT từ một tổng xuống phần còn lại (thời gian kế hoạch → trừ từng loại dừng → thời gian chạy; ngân sách → các khoản chi) → `waterfall`, với `items: [ { \"label\": \"Planned time\", \"object\", \"where\", \"aggregate\", \"field\" } ]` là CỘT XUẤT PHÁT (một chỉ số như của kpis) và `groupBy` + `aggregate` là các khoản trừ. Không tự vẽ Pareto/waterfall bằng widget."
    };

    /// <summary>Dạng xếp các nhóm giảm dần theo giá trị (xếp hạng / nguyên nhân / tổn thất lớn trước).</summary>
    private static bool Ranked(string type) => type is "hbar" or "pareto" or "waterfall";

    public override string Render(PocRenderKit kit, PocBlock block, UxObject? target, PocScreenContext ctx, string id)
    {
        var section = TakeSection(block, ctx);
        var title = section?.Label ?? (block.Title.Length > 0 ? block.Title : "Chart");
        var obj = kit.Model.Object(block.Object) ?? ctx.Object;
        var type = block.Chart is "line" or "area" or "bar" or "hbar" or "donut" or "pareto" or "waterfall" ? block.Chart : "bar";
        var spec = new Dictionary<string, object?> { ["type"] = type };
        if (obj != null && PocSpecModel.Field(obj, block.GroupBy) is { } group)
        {
            var records = kit.Records(obj);
            var labels = group.Type == UxFieldType.Enum && group.Options.Count > 0
                ? group.Options.ToList()
                : records.Select(r => PocSpecModel.Raw(r, group.Name)).Where(v => v.Length > 0).Distinct().OrderBy(v => v, StringComparer.Ordinal).ToList();
            var data = labels.Select(l => kit.Aggregate(obj, new Dictionary<string, string> { [group.Name] = l }, block.Aggregate, block.Field) ?? 0m).ToList();
            if (Ranked(type))
            {
                var ordered = labels.Zip(data).OrderByDescending(p => p.Second).ToList();
                labels = ordered.Select(p => p.First).ToList();
                data = ordered.Select(p => p.Second).ToList();
            }
            spec["labels"] = labels;
            spec["data"] = data;
            var source = new Dictionary<string, object?> { ["object"] = obj.Name, ["groupBy"] = group.Name, ["aggregate"] = NormalizeAggregate(block.Aggregate), ["field"] = block.Field };
            if (type == "waterfall" && block.Items.FirstOrDefault() is { } start && kit.Model.Object(start.Object) is { } startObj)
            {
                spec["start"] = new { label = start.Label.Length > 0 ? start.Label : "Total", value = kit.Aggregate(startObj, start.Where, start.Aggregate, start.Field) ?? 0m };
                source["start"] = new { label = start.Label, @object = start.Object, where = start.Where, aggregate = NormalizeAggregate(start.Aggregate), field = start.Field };
            }
            spec["source"] = source;
        }
        else
        {
            spec["labels"] = Array.Empty<string>();
            spec["data"] = Array.Empty<decimal>();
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
        if (block.Chart.Length > 0 && block.Chart is not ("line" or "area" or "bar" or "hbar" or "donut" or "pareto" or "waterfall"))
            check.Warnings.Add($"{check.Where}: chart '{block.Chart}' is not a chart type — drawn as 'bar'. Use line|area|bar|hbar|donut|pareto|waterfall.");
        if (block.Chart == "waterfall" && block.Items.FirstOrDefault() is { } start)
            check.CheckMetric(start.Object, start.Where.Keys, start.Aggregate, start.Field, $"{check.Where} waterfall start '{start.Label}'");
    }

    public override void WriteHandoff(StringBuilder sb, PocRenderedBlock block, UxObject? target)
    {
        var source = block.Source;
        sb.Append("  - ").Append(source.Chart.Length > 0 ? source.Chart : "bar").Append(" chart of ")
          .Append(PocHandoffText.Metric(source.Aggregate, source.Field, source.Object.Length > 0 ? source.Object : block.Object, new Dictionary<string, string>()))
          .Append(source.GroupBy.Length > 0 ? " by " + source.GroupBy : string.Empty).AppendLine(".");
        if (source.Chart == "pareto")
            sb.AppendLine("  - Bars sorted largest first, a cumulative-% line on a 0–100% right axis and a dashed 80% reference line.");
        if (source.Chart == "waterfall" && source.Items.FirstOrDefault() is { } start)
            sb.Append("  - Starts from \"").Append(start.Label).Append("\" (").Append(PocHandoffText.Metric(start.Aggregate, start.Field, start.Object, start.Where))
              .AppendLine("), subtracts each group largest first, ends with the remainder.");
    }
}
