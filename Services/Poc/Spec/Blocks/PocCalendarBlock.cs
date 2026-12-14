using System.Text;
using System.Text.Json;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using static ICOGenerator.Services.Poc.Spec.Blocks.PocRenderKit;
using static ICOGenerator.Services.Poc.Spec.PocSpecNames;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>Khối <c>calendar</c> — lịch tháng theo trường ngày của đối tượng.</summary>
internal sealed class PocCalendarBlock : PocObjectBlockModule
{
    public override PocBlockInfo Info { get; } = new(PocBlockType.Calendar, "Calendar")
    {
        ObjectBound = true,
        Component = "calendar",
        Patterns = new[] { UxPattern.Calendar },
        Assets = new[] { "scripts/kit-calendar.js", "styles/kit-calendar.css" },
        Prompt = "`object`: lịch tháng theo trường ngày của đối tượng."
    };

    protected override string RenderObject(PocRenderKit kit, PocBlock block, UxObject obj, PocScreenContext ctx, string id)
    {
        var dateField = obj.Fields.FirstOrDefault(f => f.Type is UxFieldType.Date or UxFieldType.DateTime);
        var status = PocSpecModel.StatusField(obj);
        var title = PocSpecModel.TitleField(obj) ?? PocSpecModel.KeyField(obj);
        var events = kit.Records(obj)
            .Where(r => dateField != null && PocSpecModel.Raw(r, dateField.Name).Length >= 10)
            .Select(r => new Dictionary<string, string>
            {
                ["id"] = RowId(obj, r),
                ["date"] = PocSpecModel.Raw(r, dateField!.Name)[..10],
                ["title"] = title != null ? PocSpecModel.Raw(r, title.Name) : RowId(obj, r),
                ["tone"] = status != null ? PocStatusTone.Of(PocSpecModel.Raw(r, status.Name)) : PocStatusTone.Info
            })
            .ToList();
        var json = JsonSerializer.Serialize(new { events });
        kit.Hooks.Add($"'{ctx.Screen.Name}': calendar #{id} (redraw with pocCalendar('#{id}', {{ events, onEventClick }}))");
        return "<div class=\"calendar\" id=\"" + id + "\" data-poc-object=\"" + E(obj.Name) + "\" data-poc-entity=\"" + E(Entity(obj))
               + "\" data-poc-date=\"" + E(dateField == null ? string.Empty : FieldKey(dateField)) + "\" data-calendar=\"" + E(json) + "\"></div>\n";
    }

    public override PocBlockShape Shape(PocRenderKit kit, PocBlock block, UxObject? target) =>
        target == null ? PocBlockShape.None : PocBlockShape.OfFields(block.Columns.Where(c => PocSpecModel.Field(target, c) != null).ToList());
}
