using System.Text;
using System.Text.Json;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using static ICOGenerator.Services.Poc.Spec.Blocks.PocRenderKit;
using static ICOGenerator.Services.Poc.Spec.PocSpecNames;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>
/// Khối <c>compare</c> — SO SÁNH vài bản ghi cạnh nhau (gói dịch vụ, báo giá, ứng viên): mỗi cột một bản ghi (chọn
/// lại bằng ô chọn trên đầu cột), mỗi dòng một trường, dòng có giá trị khác nhau được tô và lọc được "chỉ khác nhau".
/// </summary>
internal sealed class PocCompareBlock : PocObjectBlockModule
{
    public override PocBlockInfo Info { get; } = new(PocBlockType.Compare, "Comparison")
    {
        ObjectBound = true,
        FitsSide = false,
        Component = "compare",
        Assets = new[] { "scripts/kit-viz.js", "styles/kit-viz.css", "scripts/kit-compare.js", "styles/kit-compare.css" },
        Prompt = "`object`, `fields` (các trường đem so — trống ⇒ mọi trường nhập + trạng thái), tuỳ chọn `title`: so sánh 2–4 bản ghi cạnh nhau, mỗi cột một bản ghi chọn lại được, tô dòng khác nhau. Dùng khi người dùng KỂ việc so (so báo giá, so gói, so ứng viên)."
    };

    /// <summary>Số cột mở sẵn và tối đa — hơn 4 cột thì không còn đọc được cạnh nhau trên màn laptop.</summary>
    private const int Picked = 3, MaxColumns = 4, MaxDefaultFields = 12;

    private static List<UxField> FieldsOf(PocBlock block, UxObject obj)
    {
        if (block.Fields.Count > 0)
            return block.Fields.Select(n => PocSpecModel.Field(obj, n)).Where(f => f != null).Select(f => f!).ToList();
        var key = PocSpecModel.KeyField(obj);
        var title = PocSpecModel.TitleField(obj);
        var status = PocSpecModel.StatusField(obj);
        return obj.Fields.Where(f => f != key && f != title && (!f.System || f == status)).Take(MaxDefaultFields).ToList();
    }

    protected override string RenderObject(PocRenderKit kit, PocBlock block, UxObject obj, PocScreenContext ctx, string id)
    {
        var fields = FieldsOf(block, obj);
        var records = kit.Records(obj).Select(r => new
        {
            id = RowId(obj, r),
            title = Label(obj, r),
            values = fields.ToDictionary(f => FieldKey(f), f => PocSpecModel.Display(f, PocSpecModel.Raw(r, f.Name)))
        }).ToList();
        var spec = new
        {
            records,
            fields = fields.Select(f => new { key = FieldKey(f), name = f.Name, type = f.Type }).ToList(),
            picked = records.Take(Picked).Select(r => r.id).ToList(),
            max = MaxColumns,
            source = new { entity = Entity(obj) }
        };
        kit.Hooks.Add($"'{ctx.Screen.Name}': compare #{id} (redraw with pocCompare('#{id}', {{ records, fields, picked }}))");
        var head = block.Title.Trim().Length > 0
            ? "<div class=\"compare-head\"><h3 class=\"compare-title\">" + E(block.Title) + "</h3>"
              + (block.Subtitle.Length > 0 ? "<p class=\"compare-sub\">" + E(block.Subtitle) + "</p>" : string.Empty) + "</div>"
            : string.Empty;
        return "<div class=\"card compare-card\"><div class=\"card-body\">" + head
               + "<div class=\"compare\" id=\"" + id + "\" data-poc-object=\"" + E(obj.Name) + "\" data-poc-entity=\"" + E(Entity(obj))
               + "\" data-compare=\"" + E(JsonSerializer.Serialize(spec)) + "\"></div></div></div>\n";
    }

    public override void Validate(PocBlockCheck check)
    {
        if (check.Object is { } obj && RecordsOf(check.Spec, obj).Count is > 0 and < 2)
            check.Warnings.Add($"{check.Where}: a comparison needs at least two {obj.Name} records in data.");
    }

    public override PocBlockShape Shape(PocRenderKit kit, PocBlock block, UxObject? target) =>
        target == null ? PocBlockShape.None : PocBlockShape.OfFields(FieldsOf(block, target).Select(f => f.Name).ToList());

    public override void WriteHandoff(StringBuilder sb, PocRenderedBlock block, UxObject? target)
    {
        if (target != null)
            sb.AppendLine($"  - One column per record ({Picked} picked on entry, up to {MaxColumns}, each re-pickable from its header), one row per field; rows whose values differ are highlighted, with an 'Only differences' switch.");
    }
}
