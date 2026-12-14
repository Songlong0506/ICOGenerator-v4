using System.Text;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using static ICOGenerator.Services.Poc.Spec.Blocks.PocRenderKit;
using static ICOGenerator.Services.Poc.Spec.PocSpecNames;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>Khối <c>detail</c> — trang chi tiết một bản ghi: nhóm trường (mỗi nhóm một thẻ), thanh bước trạng thái và lịch sử.</summary>
internal sealed class PocDetailBlock : PocObjectBlockModule
{
    public override PocBlockInfo Info { get; } = new(PocBlockType.Detail, "Record detail")
    {
        FitsSide = true,
        ObjectBound = true,
        Component = "detail",
        Patterns = new[] { UxPattern.Detail },
        Prompt = "`object`, `groups`: `[ { \"title\": \"General\", \"fields\": [ … ] } ]` (mỗi nhóm một thẻ); có thanh bước trạng thái và lịch sử."
    };

    protected override string RenderObject(PocRenderKit kit, PocBlock block, UxObject obj, PocScreenContext ctx, string id)
    {
        var record = kit.Records(obj).FirstOrDefault();
        var status = PocSpecModel.StatusField(obj);
        var state = record != null && status != null ? PocSpecModel.Raw(record, status.Name) : string.Empty;
        var sb = new StringBuilder();
        sb.Append("<div class=\"poc-detail\" id=\"").Append(id).Append("\" data-poc-object=\"").Append(E(obj.Name))
          .Append("\" data-poc-entity=\"").Append(E(Entity(obj))).Append('"');
        if (record != null)
            sb.Append(" data-id=\"").Append(E(RowId(obj, record))).Append('"');
        sb.Append(">\n");

        var headActions = ctx.Take(UxPlacement.DetailHeader);
        if (headActions.Count > 0 || state.Length > 0)
        {
            sb.Append("<div class=\"d-flex flex-wrap align-items-center justify-content-between gap-2 mb-3\"><div data-poc-status>");
            if (state.Length > 0)
                sb.Append(Badge(state));
            sb.Append("</div><div class=\"d-flex gap-2\">").Append(kit.ActionBar(headActions, ctx, small: false, state: state)).Append("</div></div>\n");
        }
        if (obj.States.Count >= 2)
            sb.Append(Steps(obj.States, state));

        if (record == null)
        {
            sb.Append(EmptyState("No " + obj.Name.ToLowerInvariant() + " to show", "Open a record from its list to see the details here."));
            sb.Append("</div>\n");
            return sb.ToString();
        }

        var groups = block.Groups.Count > 0
            ? block.Groups.Select(g => (g.Title, Fields: g.Fields.Where(f => PocSpecModel.Field(obj, f) != null).ToList())).ToList()
            : new List<(string Title, List<string> Fields)> { ("Details", DetailFields(block, obj)) };
        sb.Append("<div class=\"row g-3\"><div class=\"").Append(obj.States.Count > 0 ? "col-lg-8" : "col-12").Append("\">");
        foreach (var (title, fields) in groups)
            sb.Append("<div class=\"card mb-3\"><div class=\"card-header\">").Append(E(title)).Append("</div><div class=\"card-body\">")
              .Append(kit.KeyValues(obj, fields, record)).Append("</div></div>");
        sb.Append("</div>");
        if (obj.States.Count > 0)
            sb.Append("<div class=\"col-lg-4\"><div class=\"card\"><div class=\"card-header\">History</div><div class=\"card-body\"><ul class=\"timeline\" id=\"")
              .Append(id).Append("-history\"><li class=\"is-muted\"><div class=\"tl-title\">")
              .Append(E(state.Length > 0 ? state : obj.States[0])).Append("</div><div class=\"tl-meta\">Current status</div></li></ul></div></div></div>");
        sb.Append("</div></div>\n");
        kit.Hooks.Add($"'{ctx.Screen.Name}': detail #{id} (history list #{id}-history)");
        return sb.ToString();
    }

    public override PocBlockShape Shape(PocRenderKit kit, PocBlock block, UxObject? target) =>
        target == null ? PocBlockShape.None : PocBlockShape.OfGroups(block.Groups.Count > 0
            ? block.Groups.Select(g => new PocRenderedGroup(g.Title, g.Fields.Where(f => PocSpecModel.Field(target, f) != null).ToList())).ToList()
            : new[] { new PocRenderedGroup("Details", DetailFields(block, target)) });

    public override void WriteHandoff(StringBuilder sb, PocRenderedBlock block, UxObject? target)
    {
        if (target == null)
            return;
        foreach (var group in block.Groups)
            sb.Append("  - Group \"").Append(group.Title).Append("\": ").AppendLine(string.Join(", ", group.Fields));
        if (target.States.Count >= 2)
            sb.AppendLine("  - Status steps above the groups and a History card listing every status change.");
    }
}
