using System.Text;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using static ICOGenerator.Services.Poc.Spec.Blocks.PocRenderKit;
using static ICOGenerator.Services.Poc.Spec.PocSpecNames;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>Khối <c>board</c> — kanban: mỗi trạng thái một cột, mỗi bản ghi một thẻ.</summary>
internal sealed class PocBoardBlock : PocObjectBlockModule
{
    public override PocBlockInfo Info { get; } = new(PocBlockType.Board, "Kanban board")
    {
        ObjectBound = true,
        Component = "board",
        Patterns = new[] { UxPattern.Board },
        Prompt = "`object`, `columns` (thông tin trên thẻ): cột theo trạng thái."
    };

    protected override string RenderObject(PocRenderKit kit, PocBlock block, UxObject obj, PocScreenContext ctx, string id)
    {
        var status = PocSpecModel.StatusField(obj);
        var columns = status != null ? OptionsOf(status) : obj.States;
        var records = kit.Records(obj);
        var cardFields = block.Columns.Where(c => PocSpecModel.Field(obj, c) != null).ToList();
        var key = PocSpecModel.KeyField(obj);
        var title = PocSpecModel.TitleField(obj);
        var rowActions = ctx.Take(UxPlacement.Row);
        var sb = new StringBuilder("<div class=\"board\" id=\"").Append(id).Append("\" data-poc-object=\"").Append(E(obj.Name))
            .Append("\" data-poc-entity=\"").Append(E(Entity(obj))).Append("\">");
        foreach (var column in columns)
        {
            var inColumn = records.Where(r => status != null && PocSpecModel.SameName(PocSpecModel.Raw(r, status.Name), column)).ToList();
            sb.Append("<div class=\"board-col\" data-state=\"").Append(E(column)).Append("\"><div class=\"board-col-head\">").Append(E(column))
              .Append(" <span class=\"badge\">").Append(inColumn.Count).Append("</span></div>");
            foreach (var record in inColumn)
            {
                sb.Append("<div class=\"board-card\" data-id=\"").Append(E(RowId(obj, record))).Append("\" data-state=\"").Append(E(column)).Append("\">");
                if (title != null) sb.Append("<div class=\"cell-main\">").Append(E(PocSpecModel.Raw(record, title.Name))).Append("</div>");
                if (key != null) sb.Append("<div class=\"cell-sub\">").Append(E(PocSpecModel.Raw(record, key.Name))).Append("</div>");
                foreach (var name in cardFields)
                {
                    var field = PocSpecModel.Field(obj, name)!;
                    sb.Append("<div class=\"small text-muted\">").Append(E(field.Name)).Append(": ").Append(kit.Cell(obj, field, PocSpecModel.Raw(record, field.Name))).Append("</div>");
                }
                if (rowActions.Count > 0)
                    sb.Append("<div class=\"d-flex gap-2 mt-2\">").Append(kit.ActionBar(rowActions, ctx, small: true, state: column)).Append("</div>");
                sb.Append("</div>");
            }
            sb.Append("</div>");
        }
        if (rowActions.Count > 0)
            sb.Append("<template data-poc-row-actions>").Append(kit.ActionBar(rowActions, ctx, small: true)).Append("</template>");
        sb.Append("</div>\n");
        if (rowActions.Count > 0 && records.Count == 0)
            sb.Append("<div hidden>").Append(kit.ActionBar(rowActions, ctx, small: true)).Append("</div>");
        kit.Hooks.Add($"'{ctx.Screen.Name}': board #{id} (cards .board-card[data-id])");
        return sb.ToString();
    }

    public override PocBlockShape Shape(PocRenderKit kit, PocBlock block, UxObject? target) =>
        target == null ? PocBlockShape.None : PocBlockShape.OfFields(block.Columns.Where(c => PocSpecModel.Field(target, c) != null).ToList());

    public override void WriteHandoff(StringBuilder sb, PocRenderedBlock block, UxObject? target)
    {
        if (target != null)
            sb.AppendLine("  - One column per status, one card per record; moving a card runs the matching status change.");
    }
}
