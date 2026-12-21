using System.Text;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using static ICOGenerator.Services.Poc.Spec.Blocks.PocRenderKit;
using static ICOGenerator.Services.Poc.Spec.PocSpecNames;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>
/// Khối <c>station</c> — TRẠM LÀM VIỆC tại hiện trường (tablet gắn ở line/máy, kiosk ở quầy): MỘT bản ghi mỗi lần
/// (ô chọn ở đầu = "line của tablet này"), dải trạng thái thật to tô màu andon kèm đồng hồ "đã ở trạng thái này bao
/// lâu", 2–4 con số lớn, và các việc tại chỗ là NÚT CỰC TO (chạm được khi đeo găng, đọc từ 1–2 m). Nút vẫn là nút
/// § 6c của renderer (<see cref="PocRenderKit.Button"/>): chuyển trạng thái, mở form, ẩn theo trạng thái
/// (<c>data-when</c>) và theo vai (<c>data-poc-roles</c>) chạy như mọi khối; mỗi bản ghi một thẻ <c>[data-id]</c> nên
/// runtime biết nút đang chạy trên line nào.
///
/// <para>
/// Ca gốc: E2E "MES Pushbelt" — operator (120 người, tablet 10", đeo găng) được đưa vào "Line Board": kanban 6 cột
/// của cả 18 line, thẻ chữ nhỏ, nút "Report Stop" / "Record Hourly Output" tràn khỏi thẻ; màn TV andon chỉ là một
/// widget tự viết nằm dưới đáy cùng màn đó.
/// </para>
/// </summary>
internal sealed class PocStationBlock : PocObjectBlockModule
{
    /// <summary>Số nút to tối đa trên một trạm — quá nữa thì phần sau vào menu "…" (trạm làm việc không phải bảng quản trị).</summary>
    internal const int MaxButtons = 6;

    public override PocBlockInfo Info { get; } = new(PocBlockType.Station, "Work station")
    {
        ObjectBound = true,
        Component = "station",
        Patterns = new[] { UxPattern.Station },
        Assets = PocShopfloor.Assets,
        Prompt = "`object` (line/máy/quầy), tuỳ chọn `fields` (2–4 con số lớn — lệnh đang chạy, kế hoạch/đã làm, tiến độ), `start` (trường ngày giờ vào trạng thái hiện tại — đồng hồ \"Stopped 12 min\"): TRẠM LÀM VIỆC tại hiện trường — chọn MỘT bản ghi ở đầu màn, dải trạng thái to tô màu andon (chạy xanh, dừng đỏ, chờ vàng), các việc tại chỗ (§ 6c `toolbar`/`row`/`detail-header`) là NÚT CỰC TO, hiện theo trạng thái. Dùng cho màn `Pattern: station` — người đứng máy, tablet ở line, kiosk; KHÔNG dùng bảng/kanban cho họ."
    };

    protected override string RenderObject(PocRenderKit kit, PocBlock block, UxObject obj, PocScreenContext ctx, string id)
    {
        var records = kit.Records(obj);
        var status = PocSpecModel.StatusField(obj);
        var since = PocShopfloor.Since(block, obj);
        var facts = PocShopfloor.Facts(block, obj, 4);
        var actions = Big(ctx.Take(UxPlacement.Toolbar, UxPlacement.Row, UxPlacement.DetailHeader, UxPlacement.Inline));
        var sb = new StringBuilder("<div class=\"station\" id=\"").Append(id).Append("\" data-poc-object=\"").Append(E(obj.Name))
            .Append("\" data-poc-entity=\"").Append(E(Entity(obj))).Append("\" data-shopfloor=\"").Append(E(PocShopfloor.Config(obj, block, facts))).Append("\">");

        if (records.Count == 0)
        {
            sb.Append(EmptyState("No " + Plural(obj.Name).ToLowerInvariant() + " yet", Plural(obj.Name) + " you add will show up here."));
            if (actions.Count > 0)
                sb.Append("<div class=\"station-actions\">").Append(kit.ActionBar(actions, ctx, small: false)).Append("</div>");
            sb.Append("</div>\n");
            return sb.ToString();
        }

        sb.Append("<div class=\"station-pick\"><label class=\"station-pick-label\" for=\"").Append(id).Append("-pick\">").Append(E(obj.Name))
          .Append("</label><select class=\"form-select form-select-lg\" id=\"").Append(id).Append("-pick\" data-station-pick>");
        foreach (var record in records)
            sb.Append("<option value=\"").Append(E(RowId(obj, record))).Append("\">").Append(E(PocShopfloor.Name(obj, record))).Append("</option>");
        sb.Append("</select></div>");

        var first = true;
        foreach (var record in records)
        {
            var state = status != null ? PocSpecModel.Raw(record, status.Name) : string.Empty;
            sb.Append("<section class=\"station-card tone-").Append(PocShopfloor.Tone(state)).Append("\" data-id=\"").Append(E(RowId(obj, record))).Append('"')
              .Append(state.Length > 0 ? $" data-state=\"{E(state)}\"" : string.Empty).Append(first ? string.Empty : " hidden")
              .Append(" aria-label=\"").Append(E(PocShopfloor.Name(obj, record))).Append("\">");
            sb.Append("<div class=\"station-state\"><span class=\"station-name\">").Append(E(PocShopfloor.Name(obj, record))).Append("</span>")
              .Append("<span class=\"station-state-label\" data-station-state>").Append(E(state.Length > 0 ? state : "–")).Append("</span>");
            if (since != null)
                sb.Append("<span class=\"station-since\" data-since=\"").Append(E(PocSpecModel.Raw(record, since.Name))).Append("\"></span>");
            sb.Append("</div>");
            if (facts.Count > 0)
            {
                sb.Append("<dl class=\"station-facts\">");
                foreach (var fact in facts)
                    sb.Append("<div class=\"station-fact\"><dt>").Append(E(fact.Name)).Append("</dt><dd data-field=\"").Append(E(FieldKey(fact))).Append("\">")
                      .Append(kit.Cell(obj, fact, PocSpecModel.Raw(record, fact.Name))).Append("</dd></div>");
                sb.Append("</dl>");
            }
            if (actions.Count > 0)
                sb.Append("<div class=\"station-actions\">").Append(kit.ActionBar(actions, ctx, small: false, state: status != null ? state : null)).Append("</div>");
            sb.Append("</section>");
            first = false;
        }
        sb.Append("</div>\n");
        kit.Hooks.Add($"'{ctx.Screen.Name}': station #{id} (one .station-card[data-id] per record; select [data-station-pick] picks the record)");
        return sb.ToString();
    }

    /// <summary>
    /// Nút của trạm: tất cả đứng ngoài (không menu "…") — trạm chỉ chở vài việc tại chỗ; quá <see cref="MaxButtons"/>
    /// thì phần sau vào menu. Nút primary giữ nguyên độ nổi.
    /// </summary>
    private static List<UxAction> Big(List<UxAction> actions) =>
        actions.Select((a, i) => new UxAction
        {
            Task = a.Task, Label = a.Label, Placement = a.Placement, WhenState = a.WhenState, Form = a.Form,
            Prominence = i >= MaxButtons ? UxProminence.Overflow : a.Prominence == UxProminence.Primary ? UxProminence.Primary : UxProminence.Secondary
        }).ToList();

    public override PocBlockShape Shape(PocRenderKit kit, PocBlock block, UxObject? target) =>
        target == null ? PocBlockShape.None : PocBlockShape.OfFields(PocShopfloor.Facts(block, target, 4).Select(f => f.Name).ToList());

    public override void WriteHandoff(StringBuilder sb, PocRenderedBlock block, UxObject? target)
    {
        if (target == null)
            return;
        sb.AppendLine("  - Shop-floor station (tablet/kiosk): one record at a time, picked at the top (a fixed device keeps its record).");
        sb.AppendLine("  - Full-width state band coloured by andon convention (running green, stopped/escalated red, waiting/changeover amber)"
                      + (PocShopfloor.Since(block.Source, target) is { } since ? $", with the time spent in the state counted from \"{since.Name}\"." : "."));
        sb.AppendLine($"  - Actions are large touch buttons (min 72px high, glove-friendly), at most {MaxButtons}; each shows only in its state.");
    }
}
