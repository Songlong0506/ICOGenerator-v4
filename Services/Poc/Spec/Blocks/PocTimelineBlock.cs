using System.Globalization;
using System.Text;
using System.Text.Json;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Requirements.Ux;
using static ICOGenerator.Services.Poc.Spec.Blocks.PocRenderKit;
using static ICOGenerator.Services.Poc.Spec.PocSpecNames;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>
/// Khối <c>timeline</c> — DÒNG THỜI GIAN / Gantt (<see cref="UxDataShape.Timeline"/>): mỗi bản ghi một thanh từ
/// ngày bắt đầu đến ngày kết thúc trên trục tuần/tháng, màu theo trạng thái, có vạch hôm nay; gom thành làn theo
/// <c>groupBy</c> khi có. Bản ghi thiếu ngày kết thúc là một mốc. Bấm thanh là chọn bản ghi (thanh chọn bên dưới).
/// </summary>
internal sealed class PocTimelineBlock : PocObjectBlockModule
{
    public override PocBlockInfo Info { get; } = new(PocBlockType.Timeline, "Timeline")
    {
        ObjectBound = true,
        Component = "timeline",
        Patterns = new[] { UxPattern.Timeline },
        Assets = new[] { "scripts/kit-viz.js", "styles/kit-viz.css", "scripts/kit-timeline.js", "styles/kit-timeline.css" },
        Prompt = "`object`, tuỳ chọn `start` / `end` (trường ngày đầu và cuối của thanh — trống ⇒ cặp ngày của bảng trường), `groupBy` (trường gom thanh thành làn, vd người phụ trách), `columns` (dòng phụ của thanh): dòng thời gian / Gantt, trục tuần hoặc tháng, vạch hôm nay. Dữ liệu mẫu nên trải vài tuần đến vài tháng quanh hôm nay, có thanh nối tiếp và chồng nhau."
    };

    /// <summary>Trên khoảng này (ngày) trục mở theo tháng; ngắn hơn thì theo tuần.</summary>
    private const int MonthScaleDays = 120;

    internal static (UxField? Start, UxField? End) PeriodOf(PocBlock block, UxObject obj)
    {
        var (start, end) = UxDataShapes.Period(obj);
        if (block.Start.Trim().Length > 0) start = PocSpecModel.Field(obj, block.Start);
        if (block.End.Trim().Length > 0) end = PocSpecModel.Field(obj, block.End);
        return (start, end == start ? null : end);
    }

    protected override string RenderObject(PocRenderKit kit, PocBlock block, UxObject obj, PocScreenContext ctx, string id)
    {
        var (start, end) = PeriodOf(block, obj);
        var lane = PocSpecModel.Field(obj, block.GroupBy);
        var status = PocSpecModel.StatusField(obj);
        var key = PocSpecModel.KeyField(obj);
        var title = PocSpecModel.TitleField(obj);
        var sub = CardFields(obj, block.Columns, new[] { start, end, lane }, max: 1);
        var items = kit.Records(obj)
            .Where(r => start != null && Day(PocSpecModel.Raw(r, start.Name)) != null)
            .Select(r =>
            {
                var state = status == null ? string.Empty : PocSpecModel.Raw(r, status.Name);
                var from = Day(PocSpecModel.Raw(r, start!.Name))!;
                var to = end == null ? null : Day(PocSpecModel.Raw(r, end.Name));
                return new
                {
                    id = RowId(obj, r),
                    title = Label(obj, r),
                    key = key != null && key != title ? PocSpecModel.Raw(r, key.Name) : string.Empty,
                    start = from,
                    end = to != null && string.CompareOrdinal(to, from) >= 0 ? to : from,
                    milestone = to == null,
                    lane = lane == null ? string.Empty : PocSpecModel.Display(lane, PocSpecModel.Raw(r, lane.Name)),
                    sub = SubLines(obj, r, sub),
                    state,
                    tone = state.Length > 0 ? PocStatusTone.Of(state) : string.Empty
                };
            })
            .OrderBy(i => i.lane, StringComparer.Ordinal).ThenBy(i => i.start, StringComparer.Ordinal)
            .ToList();
        var span = items.Count == 0 ? 0
            : (DateTime.Parse(items.Max(i => i.end)!, CultureInfo.InvariantCulture) - DateTime.Parse(items.Min(i => i.start)!, CultureInfo.InvariantCulture)).TotalDays;

        var spec = new
        {
            items,
            scale = span > MonthScaleDays ? "month" : "week",
            source = new
            {
                entity = Entity(obj),
                start = start == null ? null : FieldKey(start),
                end = end == null ? null : FieldKey(end),
                lane = lane == null ? null : FieldKey(lane),
                title = title == null ? null : FieldKey(title),
                key = key == null ? null : FieldKey(key),
                status = status == null ? null : FieldKey(status),
                sub = sub.Select(n => FieldKey(PocSpecModel.Field(obj, n)!)).ToList()
            }
        };
        var rowActions = ctx.Take(UxPlacement.Row);
        kit.Hooks.Add($"'{ctx.Screen.Name}': timeline #{id} (redraw with pocTimeline('#{id}', {{ items }}); bars .gantt-bar[data-viz-item])");
        return "<div class=\"gantt\" id=\"" + id + "\" data-poc-object=\"" + E(obj.Name) + "\" data-poc-entity=\"" + E(Entity(obj))
               + "\" data-timeline=\"" + E(JsonSerializer.Serialize(spec)) + "\"></div>\n"
               + kit.SelectionBar(id, rowActions, ctx);
    }

    /// <summary>Phần ngày (yyyy-MM-dd) của một giá trị date/datetime; <c>null</c> ⇒ không đọc được.</summary>
    private static string? Day(string raw) =>
        raw.Length >= 10 && DateOnly.TryParseExact(raw[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            ? raw[..10]
            : null;

    public override void Validate(PocBlockCheck check)
    {
        var obj = check.Object;
        if (obj == null)
            return;
        var block = check.Block;
        foreach (var (name, what) in new[] { (block.Start, "start"), (block.End, "end") })
        {
            if (name.Trim().Length == 0) continue;
            var field = PocSpecModel.Field(obj, name);
            if (field == null)
                check.Errors.Add($"{check.Where}: {what} '{name}' is not a field of {obj.Name}.");
            else if (field.Type is not (UxFieldType.Date or UxFieldType.DateTime))
                check.Errors.Add($"{check.Where}: {what} '{name}' must be a date field.");
        }
        if (block.GroupBy.Trim().Length > 0 && PocSpecModel.Field(obj, block.GroupBy) == null)
            check.Errors.Add($"{check.Where}: groupBy '{block.GroupBy}' is not a field of {obj.Name}.");

        var (start, end) = PeriodOf(block, obj);
        if (start == null || start.Type is not (UxFieldType.Date or UxFieldType.DateTime))
        {
            if (block.Start.Trim().Length == 0)
                check.Errors.Add($"{check.Where}: a timeline needs a start date — {obj.Name} has no date field. Add 'Start Date' / 'End Date' in the data model or use another block.");
            return;
        }
        if (end == null)
            check.Warnings.Add($"{check.Where}: {obj.Name} has no end date field, so every record shows as a one-day milestone.");
        var records = RecordsOf(check.Spec, obj);
        if (end != null && records.Any(r => Day(PocSpecModel.Raw(r, start.Name)) is { } a && Day(PocSpecModel.Raw(r, end.Name)) is { } b && string.CompareOrdinal(b, a) < 0))
            check.Warnings.Add($"{check.Where}: some {obj.Name} in data end before they start ('{end.Name}' < '{start.Name}').");
    }

    public override PocBlockShape Shape(PocRenderKit kit, PocBlock block, UxObject? target)
    {
        if (target == null)
            return PocBlockShape.None;
        var (start, end) = PeriodOf(block, target);
        var lane = PocSpecModel.Field(target, block.GroupBy);
        var fields = new[] { start, end, lane }.Where(f => f != null).Select(f => f!.Name).ToList();
        fields.AddRange(CardFields(target, block.Columns, new[] { start, end, lane }, max: 1));
        return PocBlockShape.OfFields(fields);
    }

    public override void WriteHandoff(StringBuilder sb, PocRenderedBlock block, UxObject? target)
    {
        if (target == null)
            return;
        var (start, end) = PeriodOf(block.Source, target);
        var lane = PocSpecModel.Field(target, block.Source.GroupBy);
        sb.Append("  - One bar per record from '").Append(start?.Name ?? "?").Append('\'')
          .Append(end != null ? $" to '{end.Name}'" : " (a one-day milestone)")
          .Append(lane != null ? $", grouped in lanes by '{lane.Name}'" : string.Empty)
          .AppendLine("; colour = status; week/month scale and a today line.");
        sb.AppendLine("  - Selecting a bar shows that record in the bar under the timeline with its row actions for its status; Enter or a double click opens the record.");
    }
}
