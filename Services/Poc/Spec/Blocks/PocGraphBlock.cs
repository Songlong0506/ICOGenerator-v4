using System.Text;
using System.Text.Json;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Requirements.Ux;
using static ICOGenerator.Services.Poc.Spec.Blocks.PocRenderKit;
using static ICOGenerator.Services.Poc.Spec.PocSpecNames;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>
/// Khối <c>graph</c> — SƠ ĐỒ QUAN HỆ (<see cref="UxDataShape.Network"/>): bản ghi của đối tượng là nút, mỗi giá trị
/// của một trường tham chiếu là một đường nối có chiều tới bản ghi được tham chiếu (cùng đối tượng, hoặc đối tượng
/// khác — khi đó bản ghi đích cũng thành nút, màu theo đối tượng). Bố cục tính TẤT ĐỊNH (cùng dữ liệu, cùng hình).
/// Bấm một nút: làm nổi nút kề, thanh chọn bên dưới hiện bản ghi; hành động trên dòng chỉ hiện với nút của chính
/// đối tượng của khối.
/// </summary>
internal sealed class PocGraphBlock : PocObjectBlockModule
{
    public override PocBlockInfo Info { get; } = new(PocBlockType.Graph, "Relationship graph")
    {
        ObjectBound = true,
        Component = "graph",
        Patterns = new[] { UxPattern.Graph },
        Assets = new[] { "scripts/kit-viz.js", "styles/kit-viz.css", "scripts/kit-graph.js", "styles/kit-graph.css" },
        Prompt = "`object`, tuỳ chọn `links` (các trường tham chiếu làm đường nối — trống ⇒ mọi trường tham chiếu): sơ đồ quan hệ, bản ghi là nút, tham chiếu là đường nối có chiều; bấm nút làm nổi các nút kề. Chỉ để NHÌN — tạo/sửa quan hệ ở form của màn nhà. Dữ liệu mẫu phải có các bản ghi thật sự nối nhau."
    };

    internal static List<UxField> LinksOf(PocBlock block, UxObject obj) =>
        block.Links.Count > 0
            ? block.Links.Select(n => PocSpecModel.Field(obj, n)).Where(f => f is { Type: UxFieldType.Reference }).Select(f => f!).ToList()
            : UxDataShapes.Links(obj).ToList();

    protected override string RenderObject(PocRenderKit kit, PocBlock block, UxObject obj, PocScreenContext ctx, string id)
    {
        var links = LinksOf(block, obj);
        var status = PocSpecModel.StatusField(obj);
        var nodes = new List<object>();
        var known = new HashSet<string>(StringComparer.Ordinal);
        var edges = new List<object>();

        string NodeId(UxObject o, string rowId) => Entity(o) + ":" + rowId;

        foreach (var r in kit.Records(obj))
        {
            var state = status == null ? string.Empty : PocSpecModel.Raw(r, status.Name);
            var nid = NodeId(obj, RowId(obj, r));
            known.Add(nid);
            nodes.Add(new { id = nid, rid = RowId(obj, r), entity = Entity(obj), group = obj.Name, label = Label(obj, r), state, tone = state.Length > 0 ? PocStatusTone.Of(state) : string.Empty });
        }
        foreach (var r in kit.Records(obj))
        {
            foreach (var link in links)
            {
                var target = kit.Model.Object(link.Reference);
                if (target == null) continue;
                var targetId = kit.ReferencedId(target, PocSpecModel.Raw(r, link.Name));
                if (targetId == null) continue;
                var to = NodeId(target, targetId);
                if (known.Add(to))
                {
                    var tr = kit.Records(target).First(x => RowId(target, x) == targetId);
                    nodes.Add(new { id = to, rid = targetId, entity = Entity(target), group = target.Name, label = Label(target, tr), state = string.Empty, tone = string.Empty });
                }
                edges.Add(new { from = NodeId(obj, RowId(obj, r)), to, label = link.Name });
            }
        }

        var spec = new
        {
            nodes,
            edges,
            source = new
            {
                entity = Entity(obj),
                links = links.Select(l => new { key = FieldKey(l), name = l.Name, entity = kit.Model.Object(l.Reference) is { } t ? Entity(t) : null }).ToList()
            }
        };
        var rowActions = ctx.Take(UxPlacement.Row);
        kit.Hooks.Add($"'{ctx.Screen.Name}': graph #{id} (redraw with pocGraph('#{id}', {{ nodes, edges }}); nodes .gr-node[data-viz-item])");
        return "<div class=\"rel-graph\" id=\"" + id + "\" data-poc-object=\"" + E(obj.Name) + "\" data-poc-entity=\"" + E(Entity(obj))
               + "\" data-graph=\"" + E(JsonSerializer.Serialize(spec)) + "\"></div>\n"
               + kit.SelectionBar(id, rowActions, ctx);
    }

    public override void Validate(PocBlockCheck check)
    {
        var obj = check.Object;
        if (obj == null)
            return;
        foreach (var name in check.Block.Links)
        {
            var field = PocSpecModel.Field(obj, name);
            if (field == null)
                check.Errors.Add($"{check.Where}: link '{name}' is not a field of {obj.Name}.");
            else if (field.Type != UxFieldType.Reference)
                check.Errors.Add($"{check.Where}: link '{name}' must be a reference field.");
        }
        var links = LinksOf(check.Block, obj);
        if (links.Count == 0)
        {
            if (check.Block.Links.Count == 0)
                check.Errors.Add($"{check.Where}: a graph needs links — {obj.Name} has no reference field (e.g. 'Depends On', 'Related To'). Add one in the data model or use another block.");
            return;
        }
        var records = RecordsOf(check.Spec, obj);
        var linked = records.Count(r => links.Any(l => check.Model.Object(l.Reference) is { } t
            && ReferencedId(RecordsOf(check.Spec, t), t, PocSpecModel.Raw(r, l.Name)) != null));
        if (records.Count > 0 && linked == 0)
            check.Warnings.Add($"{check.Where}: no {obj.Name} in data links to another record through {string.Join(" / ", links.Select(l => $"'{l.Name}'"))}, so the graph has no lines.");
    }

    public override PocBlockShape Shape(PocRenderKit kit, PocBlock block, UxObject? target) =>
        target == null ? PocBlockShape.None : PocBlockShape.OfFields(LinksOf(block, target).Select(l => l.Name).ToList());

    public override void WriteHandoff(StringBuilder sb, PocRenderedBlock block, UxObject? target)
    {
        if (target == null)
            return;
        var links = LinksOf(block.Source, target);
        sb.Append("  - One node per record; one arrow per value of ")
          .Append(links.Count == 0 ? "its reference fields" : string.Join(", ", links.Select(l => $"'{l.Name}' (to {l.Reference})")))
          .AppendLine("; referenced records of other objects are nodes too, coloured by object; colour of own nodes = status.");
        sb.AppendLine("  - Selecting a node highlights its neighbours and shows that record in the bar under the graph (row actions only for this object's records); zoom in/out/fit; read-only — relations are edited in the record's form.");
    }
}
