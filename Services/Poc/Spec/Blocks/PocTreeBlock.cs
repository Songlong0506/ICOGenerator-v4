using System.Text;
using System.Text.Json;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Requirements.Ux;
using static ICOGenerator.Services.Poc.Spec.Blocks.PocRenderKit;
using static ICOGenerator.Services.Poc.Spec.PocSpecNames;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>
/// Khối <c>tree</c> — CÂY PHÂN CẤP / sơ đồ tổ chức theo trường cha của đối tượng (<see cref="UxDataShape.Tree"/>).
/// Mỗi bản ghi là một nút dưới bản ghi cha; bản ghi không có cha (hoặc cha không có trong dữ liệu) là gốc. Hai
/// cách nhìn trên cùng một cây: sơ đồ (nút xếp theo tầng, đường nối cha–con) và dàn ý (thụt lề, hợp cây rộng).
/// Bấm một nút là chọn bản ghi — thanh chọn bên dưới mang các hành động trên dòng (<see cref="PocRenderKit.SelectionBar"/>).
/// </summary>
internal sealed class PocTreeBlock : PocObjectBlockModule
{
    public override PocBlockInfo Info { get; } = new(PocBlockType.Tree, "Hierarchy")
    {
        ObjectBound = true,
        Component = "tree",
        Patterns = new[] { UxPattern.Tree },
        Assets = new[] { "scripts/kit-viz.js", "styles/kit-viz.css", "scripts/kit-hierarchy.js", "styles/kit-hierarchy.css" },
        Prompt = "`object`, tuỳ chọn `parent` (trường tham chiếu về CHÍNH đối tượng — trống ⇒ trường cha của bảng trường), `columns` (1–2 dòng phụ trên mỗi nút, vd chức danh, người phụ trách): cây phân cấp / sơ đồ tổ chức, có chế độ dàn ý; bấm nút để chọn, hành động trên dòng nằm ở thanh chọn. Dữ liệu mẫu phải có cha–con thật (2–4 tầng)."
    };

    /// <summary>Số tầng mở sẵn khi vào màn — đủ thấy hình của cây mà không bung hết một tổ chức lớn.</summary>
    private const int OpenDepth = 2;

    internal static UxField? ParentOf(PocBlock block, UxObject obj) =>
        block.Parent.Trim().Length > 0 ? PocSpecModel.Field(obj, block.Parent) : UxDataShapes.ParentField(obj);

    protected override string RenderObject(PocRenderKit kit, PocBlock block, UxObject obj, PocScreenContext ctx, string id)
    {
        var parent = ParentOf(block, obj);
        var status = PocSpecModel.StatusField(obj);
        var key = PocSpecModel.KeyField(obj);
        var title = PocSpecModel.TitleField(obj);
        var sub = CardFields(obj, block.Columns, new[] { parent });
        var records = kit.Records(obj);
        var nodes = records.Select(r =>
        {
            var state = status == null ? string.Empty : PocSpecModel.Raw(r, status.Name);
            return new
            {
                id = RowId(obj, r),
                parent = parent == null ? null : ReferencedId(records, obj, PocSpecModel.Raw(r, parent.Name)),
                title = Label(obj, r),
                key = key != null && key != title ? PocSpecModel.Raw(r, key.Name) : string.Empty,
                sub = SubLines(obj, r, sub),
                state,
                tone = state.Length > 0 ? PocStatusTone.Of(state) : string.Empty
            };
        }).ToList();

        var spec = new
        {
            nodes,
            open = OpenDepth,
            source = new
            {
                entity = Entity(obj),
                parent = parent == null ? null : FieldKey(parent),
                title = title == null ? null : FieldKey(title),
                key = key == null ? null : FieldKey(key),
                status = status == null ? null : FieldKey(status),
                sub = sub.Select(n => FieldKey(PocSpecModel.Field(obj, n)!)).ToList()
            }
        };
        var rowActions = ctx.Take(UxPlacement.Row);
        kit.Hooks.Add($"'{ctx.Screen.Name}': tree #{id} (redraw with pocOrgChart('#{id}', {{ nodes }}); nodes .org-node[data-viz-item])");
        return "<div class=\"org-chart\" id=\"" + id + "\" data-poc-object=\"" + E(obj.Name) + "\" data-poc-entity=\"" + E(Entity(obj))
               + "\" data-org-chart=\"" + E(JsonSerializer.Serialize(spec)) + "\"></div>\n"
               + kit.SelectionBar(id, rowActions, ctx);
    }

    public override void Validate(PocBlockCheck check)
    {
        var obj = check.Object;
        if (obj == null)
            return;
        var parent = ParentOf(check.Block, obj);
        if (parent == null)
        {
            check.Errors.Add(check.Block.Parent.Trim().Length > 0
                ? $"{check.Where}: parent '{check.Block.Parent}' is not a field of {obj.Name}."
                : $"{check.Where}: a tree needs a parent field — a reference field of {obj.Name} that points to {obj.Name} (e.g. 'Parent Unit', 'Reports To'). Add it in the data model or use another block.");
            return;
        }
        if (parent.Type != UxFieldType.Reference || !PocSpecModel.SameName(parent.Reference, obj.Name))
        {
            check.Errors.Add($"{check.Where}: parent '{parent.Name}' must be a reference field of {obj.Name} that points to {obj.Name}.");
            return;
        }

        var records = RecordsOf(check.Spec, obj);
        if (records.Count == 0)
            return;
        var parents = records.ToDictionary(r => RowId(obj, r), r => ReferencedId(records, obj, PocSpecModel.Raw(r, parent.Name)));
        if (parents.Values.All(p => p != null))
            check.Warnings.Add($"{check.Where}: every {obj.Name} in data has a parent, so the tree has no root. Leave '{parent.Name}' empty on the top record(s).");
        else if (parents.Values.All(p => p == null))
            check.Warnings.Add($"{check.Where}: no {obj.Name} in data has a parent, so the tree is flat. Give the sample records a real hierarchy (2–4 levels) through '{parent.Name}'.");
        foreach (var start in parents.Keys)
        {
            var seen = new HashSet<string> { start };
            for (var at = parents[start]; at != null && parents.ContainsKey(at); at = parents[at])
            {
                if (seen.Add(at))
                    continue;
                check.Warnings.Add($"{check.Where}: {obj.Name} '{start}' is its own ancestor through '{parent.Name}' — a tree has no cycles.");
                return;
            }
        }
    }

    public override PocBlockShape Shape(PocRenderKit kit, PocBlock block, UxObject? target)
    {
        if (target == null)
            return PocBlockShape.None;
        var parent = ParentOf(block, target);
        var fields = new List<string>();
        if (parent != null) fields.Add(parent.Name);
        fields.AddRange(CardFields(target, block.Columns, new[] { parent }));
        return PocBlockShape.OfFields(fields);
    }

    public override void WriteHandoff(StringBuilder sb, PocRenderedBlock block, UxObject? target)
    {
        if (target == null)
            return;
        var parent = ParentOf(block.Source, target);
        sb.Append("  - One node per record under its parent")
          .Append(parent != null ? $" ('{parent.Name}')" : string.Empty)
          .AppendLine("; records without a parent are roots. Chart and outline views of the same tree; the first " + OpenDepth + " levels open on entry; each branch expands and collapses.");
        sb.AppendLine("  - Selecting a node shows that record in the bar under the tree with its row actions for its status; Enter or a double click opens the record.");
    }
}
