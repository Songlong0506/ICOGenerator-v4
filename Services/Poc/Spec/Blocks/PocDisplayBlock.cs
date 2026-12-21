using System.Text;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using static ICOGenerator.Services.Poc.Spec.Blocks.PocRenderKit;
using static ICOGenerator.Services.Poc.Spec.PocSpecNames;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>
/// Khối <c>display</c> — MÀN HIỂN THỊ TREO TƯỜNG (TV andon, bảng điều phối): mỗi bản ghi một ô lớn tô kín màu andon
/// theo trạng thái, tên + 1–2 con số chữ to đọc từ xa, đồng hồ "đã ở trạng thái này bao lâu", gom theo nhóm
/// (<c>groupBy</c> — công đoạn, khu) và nút "Full screen" ẩn menu + thanh trên cùng như một TV thật. Không có nút
/// thao tác (luật <c>display-with-edits</c> của bản thiết kế): trạng thái đổi ở trạm làm việc / màn nhà, ô tự đổi theo
/// <c>pocStore</c> (<c>scripts/kit-shopfloor.js</c>) và ô đỏ nhấp nháy.
///
/// <para>
/// Ca gốc: E2E "MES Pushbelt" — "Andon TV View" của bản thiết kế chỉ là một nút trên bảng quản trị line, agent POC
/// tự vẽ nó bằng một widget có ô chọn line, đặt dưới kanban và bảng 18 dòng — không ai treo được màn đó lên TV.
/// </para>
/// </summary>
internal sealed class PocDisplayBlock : PocObjectBlockModule
{
    public override PocBlockInfo Info { get; } = new(PocBlockType.Display, "Wall display")
    {
        ObjectBound = true,
        Component = "display",
        Patterns = new[] { UxPattern.Display },
        Assets = PocShopfloor.Assets,
        Prompt = "`object`, tuỳ chọn `groupBy` (gom ô theo khu/công đoạn), `fields` (1–2 con số lớn trên ô), `start` (trường ngày giờ vào trạng thái hiện tại — đồng hồ trên ô đỏ/vàng): MÀN TREO TƯỜNG / TV — mỗi bản ghi một ô lớn tô kín màu andon, chữ số đọc từ xa, tự cập nhật, nút Full screen. KHÔNG có nút thao tác. Dùng cho màn `Pattern: display` (andon, bảng điều phối) — không vẽ TV bằng widget."
    };

    protected override string RenderObject(PocRenderKit kit, PocBlock block, UxObject obj, PocScreenContext ctx, string id)
    {
        var records = kit.Records(obj);
        var status = PocSpecModel.StatusField(obj);
        var since = PocShopfloor.Since(block, obj);
        var facts = PocShopfloor.Facts(block, obj, 2);
        var group = PocSpecModel.Field(obj, block.GroupBy);
        // Việc đọc (xem trạng thái trên TV) của § 6c là chính màn này: nhãn của nó thành dòng chú thích, không thành nút.
        var reads = ctx.Take(UxPlacement.Section, UxPlacement.Toolbar, UxPlacement.Row, UxPlacement.Filter, UxPlacement.DetailHeader);

        var sb = new StringBuilder("<div class=\"tv-board\" id=\"").Append(id).Append("\" data-poc-object=\"").Append(E(obj.Name))
            .Append("\" data-poc-entity=\"").Append(E(Entity(obj))).Append('"')
            .Append(group != null ? $" data-group=\"{E(FieldKey(group))}\"" : string.Empty)
            .Append(" data-shopfloor=\"").Append(E(PocShopfloor.Config(obj, block, facts))).Append("\">");
        sb.Append("<div class=\"tv-bar\"><span class=\"tv-title\">").Append(E(reads.FirstOrDefault()?.Label ?? Plural(obj.Name))).Append("</span>")
          .Append(string.Concat(reads.Skip(1).Select(a => "<span class=\"visually-hidden\">" + E(a.Label) + "</span>")))
          .Append("<span class=\"tv-clock\" data-tv-clock aria-live=\"off\"></span>")
          .Append("<button type=\"button\" class=\"btn btn-outline-secondary btn-sm tv-full\" data-tv-full data-no-toast><i class=\"bi bi-arrows-fullscreen me-1\" aria-hidden=\"true\"></i>Full screen</button></div>");

        if (records.Count == 0)
        {
            sb.Append(EmptyState("No " + Plural(obj.Name).ToLowerInvariant() + " to show", Plural(obj.Name) + " appear here as soon as they exist."));
            sb.Append("</div>\n");
            return sb.ToString();
        }

        var groups = group == null
            ? new List<(string Name, List<IReadOnlyDictionary<string, System.Text.Json.JsonElement>> Items)> { (string.Empty, records.ToList()) }
            : records.GroupBy(r => PocSpecModel.Raw(r, group.Name)).Select(g => (g.Key, g.ToList())).ToList();
        foreach (var (name, items) in groups)
        {
            sb.Append("<div class=\"tv-group\">");
            if (name.Length > 0)
                sb.Append("<h3 class=\"tv-group-head\">").Append(E(name)).Append("</h3>");
            sb.Append("<div class=\"tv-grid\">");
            foreach (var record in items)
            {
                var state = status != null ? PocSpecModel.Raw(record, status.Name) : string.Empty;
                sb.Append("<div class=\"tv-tile tone-").Append(PocShopfloor.Tone(state)).Append("\" data-id=\"").Append(E(RowId(obj, record))).Append('"')
                  .Append(state.Length > 0 ? $" data-state=\"{E(state)}\"" : string.Empty).Append('>')
                  .Append("<div class=\"tv-name\">").Append(E(PocShopfloor.Name(obj, record))).Append("</div>")
                  .Append("<div class=\"tv-state\" data-station-state>").Append(E(state.Length > 0 ? state : "–")).Append("</div>");
                foreach (var fact in facts)
                    sb.Append("<div class=\"tv-fact\"><span class=\"tv-fact-label\">").Append(E(fact.Name)).Append("</span><span class=\"tv-fact-value\" data-field=\"")
                      .Append(E(FieldKey(fact))).Append("\">").Append(E(PocSpecModel.Display(fact, PocSpecModel.Raw(record, fact.Name)))).Append("</span></div>");
                if (since != null)
                    sb.Append("<div class=\"tv-since\" data-since=\"").Append(E(PocSpecModel.Raw(record, since.Name))).Append("\"></div>");
                sb.Append("</div>");
            }
            sb.Append("</div></div>");
        }
        sb.Append("</div>\n");
        kit.Hooks.Add($"'{ctx.Screen.Name}': wall display #{id} (tiles .tv-tile[data-id]; redrawn from pocStore by kit-shopfloor.js)");
        return sb.ToString();
    }

    public override void Validate(PocBlockCheck check)
    {
        if (check.Object != null && check.Block.GroupBy.Length > 0 && PocSpecModel.Field(check.Object, check.Block.GroupBy) == null)
            check.Errors.Add($"{check.Where}: groupBy '{check.Block.GroupBy}' is not a field of {check.Object.Name}.");
    }

    public override PocBlockShape Shape(PocRenderKit kit, PocBlock block, UxObject? target) =>
        target == null ? PocBlockShape.None : PocBlockShape.OfFields(PocShopfloor.Facts(block, target, 2).Select(f => f.Name).ToList());

    public override void WriteHandoff(StringBuilder sb, PocRenderedBlock block, UxObject? target)
    {
        if (target == null)
            return;
        sb.AppendLine("  - Wall/TV display, read-only: one large tile per record, filled with its andon colour (running green, stopped/escalated red and pulsing, waiting/changeover amber).");
        if (block.Source.GroupBy.Length > 0)
            sb.Append("  - Tiles grouped by ").Append(block.Source.GroupBy).AppendLine(".");
        sb.AppendLine("  - Updates live when a record changes; \"Full screen\" hides the menu and top bar for an unattended TV; a live clock sits in the bar.");
    }
}
