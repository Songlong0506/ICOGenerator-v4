using System.Text;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using static ICOGenerator.Services.Poc.Spec.Blocks.PocRenderKit;
using static ICOGenerator.Services.Poc.Spec.PocSpecNames;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>Khối <c>list-detail</c> — danh sách bên trái + khung chi tiết của dòng đang chọn bên phải.</summary>
internal sealed class PocListDetailBlock : PocObjectBlockModule
{
    public override PocBlockInfo Info { get; } = new(PocBlockType.ListDetail, "List with detail panel")
    {
        ObjectBound = true,
        IdKind = "list", // giữ đúng các id đã có trước khi khối được neo
        Component = "list-detail",
        Patterns = new[] { UxPattern.ListDetail },
        Assets = new[] { "scripts/table.js", "scripts/kit-list-detail.js", "styles/kit-list-detail.css" },
        Prompt = "`object`, `columns`, `pageSize` (trống ⇒ 8): danh sách bên trái + khung chi tiết của dòng đang chọn bên phải."
    };

    protected override string RenderObject(PocRenderKit kit, PocBlock block, UxObject obj, PocScreenContext ctx, string id)
    {
        var detailId = id + "-detail";
        var sb = new StringBuilder("<div class=\"split\"><div class=\"split-list\">");
        sb.Append(kit.Toolbar(block, obj, ctx, id));
        sb.Append(kit.BulkBar(ctx, id));
        sb.Append(kit.TableMarkup(block, obj, ctx, id, compact: true));
        var first = kit.Records(obj).FirstOrDefault();
        sb.Append("</div><aside class=\"split-detail\" id=\"").Append(detailId).Append("\" data-poc-detail-for=\"#").Append(id)
          .Append("\" data-poc-entity=\"").Append(E(Entity(obj))).Append('"')
          .Append(first != null ? $" data-id=\"{E(RowId(obj, first))}\"" : string.Empty)
          .Append(" aria-label=\"").Append(E(obj.Name)).Append(" detail\" aria-live=\"polite\">");
        var status = PocSpecModel.StatusField(obj);
        var headActions = ctx.Take(UxPlacement.DetailHeader);
        if (first == null)
        {
            sb.Append(EmptyState("Nothing selected", "Select a " + obj.Name.ToLowerInvariant() + " to see its details."));
            // Nút đầu khung vẫn phải có trong DOM (ẩn) để runtime bật khi có bản ghi.
            if (headActions.Count > 0)
                sb.Append("<div class=\"d-flex gap-2\" hidden>").Append(kit.ActionBar(headActions, ctx, small: true)).Append("</div>");
        }
        else
        {
            var key = PocSpecModel.KeyField(obj);
            var title = PocSpecModel.TitleField(obj);
            var state = status != null ? PocSpecModel.Raw(first, status.Name) : string.Empty;
            sb.Append("<div class=\"split-detail-head\"><div><h3><span data-poc-key>").Append(E(key != null ? PocSpecModel.Raw(first, key.Name) : obj.Name)).Append("</span>");
            if (status != null)
                sb.Append(" <span data-poc-status>").Append(state.Length > 0 ? Badge(state) : string.Empty).Append("</span>");
            sb.Append("</h3>");
            if (title != null)
                sb.Append("<div class=\"page-sub\" data-poc-title>").Append(E(PocSpecModel.Raw(first, title.Name))).Append("</div>");
            sb.Append("</div><div class=\"d-flex gap-2\">").Append(kit.ActionBar(headActions, ctx, small: true, state: state)).Append("</div></div>");
            sb.Append("<div class=\"split-detail-body\"><h4>Details</h4>").Append(kit.KeyValues(obj, DetailFields(block, obj), first)).Append("</div>");
        }
        sb.Append("</aside></div>\n");
        kit.Hooks.Add($"'{ctx.Screen.Name}': list #{id} + detail #{detailId} (listen to 'poc:select')");
        return sb.ToString();
    }

    public override PocBlockShape Shape(PocRenderKit kit, PocBlock block, UxObject? target) =>
        target == null ? PocBlockShape.None : new PocBlockShape(kit.Columns(block, target, compact: true), kit.FilterFields(block, target).ToList(), PageSize(block, compact: true), Array.Empty<PocRenderedGroup>());

    public override void WriteHandoff(StringBuilder sb, PocRenderedBlock block, UxObject? target)
    {
        if (target == null)
            return;
        PocTableBlock.WriteListHandoff(sb, block);
        sb.AppendLine("  - Selecting a row shows its details in the panel on the right.");
    }
}
