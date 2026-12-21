using System.Text;
using System.Text.Json;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using static ICOGenerator.Services.Poc.Spec.Blocks.PocRenderKit;
using static ICOGenerator.Services.Poc.Spec.PocSpecNames;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>
/// Khối <c>widget</c> — COMPONENT TỰ VIẾT CÓ KIỂM SOÁT, cho màn mà danh mục khối không có đúng hình dạng nghiệp vụ:
/// lưới thẻ sản phẩm của một chợ, luồng tin nhắn, sơ đồ mặt bằng/chỗ ngồi, bản đồ tuyến, mô phỏng… Agent viết THÂN
/// hàm vẽ <c>function (root, api)</c> và CSS riêng; <c>kit-widget.js</c> chạy nó trong một khung cô lập (iframe
/// sandbox, CSP không mạng) và trao đúng API hẹp: bản ghi mẫu của các đối tượng khai báo (đọc, vẽ lại khi dữ liệu
/// đổi), token của hệ thiết kế, chọn/mở bản ghi, và CHẠY hành động trên dòng của màn (<c>api.action</c>). Widget
/// không tự ghi dữ liệu: chuyển trạng thái, sửa, xoá đều là nút của thanh chọn bên dưới (hoặc <c>api.action</c> bấm
/// đúng nút đó), nên đi qua đúng runtime như mọi khối khác — hộp xác nhận, luật <c>pocAction</c>, kịch bản UAT.
/// <c>fit</c> cho widget làm nội dung chính của màn: khung cao theo nội dung, không đóng khung thẻ.
///
/// Mọi widget bị đếm trong báo cáo của lượt dựng, được runtime checker chạy thử trên Chromium (lỗi, không vẽ gì)
/// và được gói bàn giao nêu riêng — kèm mã nguồn — như phần dev phải tự dựng.
/// </summary>
internal sealed class PocWidgetBlock : PocBlockModule
{
    public override PocBlockInfo Info { get; } = new(PocBlockType.Widget, "Custom widget")
    {
        Component = "widget",
        FitsSide = true,
        HandoffNamesObject = false,
        Assets = new[] { "scripts/kit-viz.js", "styles/kit-viz.css", "scripts/kit-widget.js", "styles/kit-widget.css" },
        Prompt = "component tự viết khi các khối ở trên KHÔNG mang đúng ý nghĩa của màn (lưới thẻ sản phẩm, luồng chat, sơ đồ chỗ ngồi…). `reason` (BẮT BUỘC: màn cần hình dạng gì mà khối có sẵn không có), `script` (THÂN hàm vẽ `function (root, api)`), tuỳ chọn `style` (CSS riêng, chỉ token), `object` (đối tượng chính — chọn bản ghi của nó hiện thanh hành động trên dòng; `api.action` chạy các hành động đó), `objects` (đối tượng đọc thêm), `fit` (true ⇒ nội dung chính của màn: cao theo nội dung, không khung thẻ), `height` (px, 160–800; mặc định 360, với `fit` là chiều cao tối thiểu), `title`. Chạy CÔ LẬP: không mạng, không window/document, chỉ API trong mục \"Component tự viết\". Bị đếm, chạy thử trên trình duyệt và nêu riêng trong gói bàn giao."
    };

    /// <summary>Các đối tượng widget được đọc: đối tượng chính trước, rồi <c>objects</c> (không trùng).</summary>
    internal static List<UxObject> ObjectsOf(PocSpecModel model, PocBlock block)
    {
        var list = new List<UxObject>();
        foreach (var name in new[] { block.Object }.Concat(block.Objects))
            if (model.Object(name) is { } obj && !list.Contains(obj))
                list.Add(obj);
        return list;
    }

    public override string Render(PocRenderKit kit, PocBlock block, UxObject? target, PocScreenContext ctx, string id)
    {
        var main = kit.Model.Object(block.Object);
        var objects = ObjectsOf(kit.Model, block);
        var entities = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var obj in objects)
        {
            var title = PocSpecModel.TitleField(obj);
            var key = PocSpecModel.KeyField(obj);
            var status = PocSpecModel.StatusField(obj);
            var sub = CardFields(obj, Array.Empty<string>(), Array.Empty<UxField?>());
            entities[Entity(obj)] = new
            {
                name = obj.Name,
                source = new
                {
                    title = title == null ? null : FieldKey(title),
                    key = key == null ? null : FieldKey(key),
                    status = status == null ? null : FieldKey(status),
                    sub = sub.Select(n => FieldKey(PocSpecModel.Field(obj, n)!)).ToList()
                }
            };
        }
        var spec = new
        {
            title = block.Title,
            height = PocWidgetCode.HeightOf(block),
            fit = block.Fit,
            main = main == null ? null : Entity(main),
            entities,
            script = block.Script,
            style = block.Style
        };

        kit.Custom.Add($"'{ctx.Screen.Name}' widget #{id}: {block.Reason}");
        kit.Hooks.Add($"'{ctx.Screen.Name}': widget #{id} (runs isolated; reads {(objects.Count == 0 ? "no object" : string.Join(", ", objects.Select(o => o.Name)))})");

        var rowActions = main == null ? new List<UxAction>() : ctx.Take(UxPlacement.Row);
        // fit = nội dung chính của màn: nằm thẳng trên nền trang như một bảng hay lưới thư viện, không hộp lồng hộp.
        var sb = new StringBuilder(block.Fit
            ? "<div class=\"widget-fit mb-3\"><div>"
            : "<div class=\"card widget-card mb-3\"><div class=\"card-body\">");
        if (block.Title.Trim().Length > 0)
            sb.Append("<h3 class=\"widget-title\">").Append(E(block.Title)).Append("</h3>");
        sb.Append("<div class=\"poc-widget").Append(block.Fit ? " is-fit" : string.Empty).Append("\" id=\"").Append(id)
          .Append("\" data-poc-widget=\"").Append(E(block.Reason)).Append('"');
        if (main != null)
            sb.Append(" data-poc-object=\"").Append(E(main.Name)).Append("\" data-poc-entity=\"").Append(E(Entity(main))).Append('"');
        sb.Append(" data-widget=\"").Append(E(JsonSerializer.Serialize(spec))).Append("\"></div>");
        sb.Append("</div></div>\n");
        if (main != null)
            sb.Append(kit.SelectionBar(id, rowActions, ctx));
        return sb.ToString();
    }

    public override void Validate(PocBlockCheck check)
    {
        var block = check.Block;
        if (block.Reason.Trim().Length == 0)
            check.Errors.Add($"{check.Where}: a widget needs a 'reason' — what shape this screen needs that the standard blocks (table, board, library, calendar, tree, timeline, graph, chart…) do not have.");
        check.Errors.AddRange(PocWidgetCode.ScriptProblems(block.Script, check.Where));
        check.Errors.AddRange(PocWidgetCode.StyleProblems(block.Style, check.Where));
        if (block.Height != 0 && (block.Height < PocWidgetCode.MinHeight || block.Height > PocWidgetCode.MaxHeight))
            check.Warnings.Add($"{check.Where}: height {block.Height} is outside {PocWidgetCode.MinHeight}–{PocWidgetCode.MaxHeight}; the widget is drawn {PocWidgetCode.HeightOf(block)}px high.");
        foreach (var name in block.Objects.Where(n => check.Model.Object(n) == null))
            check.Errors.Add($"{check.Where}: object '{name}' in 'objects' is not in the design.");
        foreach (var obj in ObjectsOf(check.Model, block).Where(o => RecordsOf(check.Spec, o).Count == 0))
            check.Warnings.Add($"{check.Where}: {obj.Name} has no records in data, so the widget has nothing of it to draw.");

        // Đếm một lần cho cả bản demo: câu nhắc đứng ở widget VƯỢT ngưỡng đầu tiên.
        var widgets = check.Spec.Screens.SelectMany(s => s.Blocks).Where(b => b.Type == PocBlockType.Widget).ToList();
        if (widgets.Count > PocWidgetCode.MaxPerPoc && ReferenceEquals(widgets[PocWidgetCode.MaxPerPoc], block))
            check.Warnings.Add($"This POC has {widgets.Count} widgets. Each one is code the dev team must build by hand — keep at most {PocWidgetCode.MaxPerPoc}: a widget for the screens whose meaning no standard block carries, the standard blocks (table, form, chart…) for the rest.");
    }

    public override PocBlockShape Shape(PocRenderKit kit, PocBlock block, UxObject? target) => PocBlockShape.None;

    public override void WriteHandoff(StringBuilder sb, PocRenderedBlock block, UxObject? target)
    {
        var source = block.Source;
        sb.Append("  - HAND-BUILT WIDGET — not a component of the UI library; build it as a component of its own and review it with the designer. Why: ").AppendLine(source.Reason.Trim());
        var reads = new[] { source.Object }.Concat(source.Objects).Where(n => n.Trim().Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        sb.Append("  - Reads (sample data, read-only): ").Append(reads.Count == 0 ? "no object — tokens only" : string.Join(", ", reads))
          .Append("; ").Append(source.Fit
              ? $"as tall as its content (at least {PocWidgetCode.HeightOf(source)}px) — the main content of the screen"
              : $"{PocWidgetCode.HeightOf(source)}px high")
          .AppendLine("; redraws when that data changes.");
        if (source.Object.Trim().Length > 0)
            sb.Append("  - Selecting a ").Append(source.Object).AppendLine(" in the widget shows it in the bar under the widget with the screen's row actions and Open; Enter or a double click opens it. Buttons drawn inside the widget run those same row actions (api.action) — they write nothing themselves.");
        sb.AppendLine("  - The POC runs it isolated (no network, design tokens only). Its source as written in the POC:");
        sb.AppendLine();
        sb.AppendLine("```js").AppendLine(source.Script.TrimEnd()).AppendLine("```");
        if (source.Style.Trim().Length > 0)
            sb.AppendLine().AppendLine("```css").AppendLine(source.Style.TrimEnd()).AppendLine("```");
        sb.AppendLine();
    }
}
