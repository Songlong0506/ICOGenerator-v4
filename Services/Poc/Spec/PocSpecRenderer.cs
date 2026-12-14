using System.Net;
using System.Text;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Poc.Spec.Blocks;

namespace ICOGenerator.Services.Poc.Spec;

/// <summary>Kết quả dựng: phần nội dung (các section + modal) và các tham số của shell.</summary>
public sealed record PocSpecRendering(
    string Content,
    string AppName,
    string Breadcrumb,
    IReadOnlyList<PocNavItem> NavItems,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> CustomBlocks,
    IReadOnlyList<string> Hooks,
    IReadOnlyList<PocRenderedBlock> Blocks);

/// <summary>
/// Một khối ĐÃ DỰNG: khoá neo (<c>data-poc-block</c>, cũng là id của phần tử chính khi khối có id) + thứ bộ dựng đã
/// giải ra cho nó (cột/trường/bộ lọc/cỡ trang sau khi áp mặc định). Ghi chú review và đặc tả bàn giao dùng chung
/// danh sách này, nên "khối X" ở hai nơi là cùng một khối.
/// </summary>
public sealed record PocRenderedBlock(
    string Screen,
    string Key,
    string Type,
    string Object,
    IReadOnlyList<string> Fields,
    IReadOnlyList<string> Filters,
    int PageSize,
    IReadOnlyList<PocRenderedGroup> Groups,
    PocBlock Source,
    string Region = PocBlockRegion.Main);

/// <summary>Một nhóm trường có tiêu đề của khối đã dựng (nhóm của chi tiết, bước của wizard).</summary>
public sealed record PocRenderedGroup(string Title, IReadOnlyList<string> Fields);

/// <summary>
/// Dựng TẤT ĐỊNH vùng POC_CONTENT của bản demo từ đặc tả màn hình (<see cref="PocScreenSpec"/>) + bản thiết kế UX.
///
/// Mọi quyết định trình bày mà trước đây model tự viết bằng HTML (và mỗi lượt viết một kiểu) nằm ở đây, một lần:
/// đầu màn, thanh công cụ, ô hai dòng mã + tên, badge trạng thái theo nghĩa (<see cref="PocStatusTone"/>), cột số
/// căn phải, nút theo VỊ TRÍ/ĐỘ NỔI/ĐIỀU KIỆN của § 6c (nút <c>when</c> ẩn ở dòng không đúng trạng thái nhưng vẫn có
/// trong DOM để runtime bật lại), ô nhập + ràng buộc + câu báo lỗi theo bảng trường § 6e, và các khối mẫu của shell
/// (split, wizard, lịch, thư viện, tab danh mục, dashboard). Model chỉ còn chọn KHỐI và dữ liệu mẫu.
///
/// Không hành động nào của § 6c bị rơi: hành động không khối nào nhận (vd hành động <c>row</c> trên màn không có
/// bảng) được đặt ở đầu màn, để cổng audit "thiếu nút" chỉ còn bắt lỗi của thiết kế chứ không của bộ dựng.
/// Đầu ra dùng đúng lớp/thuộc tính mà audit, runtime checker và UAT đã hiểu — nên mọi cổng hiện có chạy nguyên.
///
/// Lớp này chỉ ĐIỀU PHỐI: dựng từng màn (đầu màn + các khối + hành động còn lại), bọc neo quanh mỗi khối, nối modal
/// và đảo dữ liệu. Cách dựng TỪNG LOẠI khối nằm trong module của nó (<see cref="PocBlockCatalog"/>); mảnh giao diện
/// dùng chung nằm trong <see cref="PocRenderKit"/>.
/// </summary>
public sealed class PocSpecRenderer
{
    private readonly PocSpecModel _model;
    private readonly PocScreenSpec _spec;
    private readonly PocRenderKit _kit;
    private readonly List<PocRenderedBlock> _blocks = new();

    private PocSpecRenderer(PocSpecModel model, PocScreenSpec spec)
    {
        _model = model;
        _spec = spec;
        _kit = new PocRenderKit(model, spec);
    }

    public static PocSpecRendering Render(PocSpecModel model, PocScreenSpec spec) =>
        new PocSpecRenderer(model, spec).Run();

    private PocSpecRendering Run()
    {
        var nav = PocSpecNavigation.Build(_model);
        var firstLeaf = PocSpecNavigation.FirstLeaf(nav);
        var active = _model.Blueprint.Screens.FirstOrDefault(s => PocSpecModel.SameName(s.Name, firstLeaf))
                     ?? _model.Blueprint.Screens.FirstOrDefault(s => s.Entry == UxEntry.Nav)
                     ?? _model.Blueprint.Screens.FirstOrDefault();

        var sb = new StringBuilder();
        foreach (var screen in _model.Blueprint.Screens)
        {
            var ir = _spec.Screens.FirstOrDefault(s => PocSpecModel.SameName(s.Screen, screen.Name));
            sb.Append(RenderScreen(screen, ir, screen == active));
        }
        sb.Append(_kit.Modals);
        sb.Append(_kit.DataIsland());

        var appName = _spec.AppName.Trim();
        var roles = _kit.Roles;
        return new PocSpecRendering(
            sb.ToString(),
            appName,
            firstLeaf.Length > 0 ? "Home > " + firstLeaf : "Home",
            nav,
            roles.Count >= 2 ? roles : Array.Empty<string>(),
            _kit.Custom,
            _kit.Hooks,
            _blocks);
    }

    // ---------------------------------------------------------------- màn hình

    private string RenderScreen(UxScreen screen, PocScreen? ir, bool active)
    {
        var ctx = new PocScreenContext
        {
            Screen = screen,
            Slug = PocSpecModel.Slug(screen.Name),
            Object = _model.Object(screen.Object),
            Pending = screen.Actions.Where(a => !string.IsNullOrWhiteSpace(a.Label)).ToList()
        };

        var blocks = ir?.Blocks.Count > 0 ? ir.Blocks : PocSpecDefaults.BlocksFor(_model, screen);
        var body = RenderBody(blocks, ctx);

        // Đầu màn đi SAU thân: các khối nhận hành động của mình trước, phần còn lại của § 6c lên page-actions.
        var headActions = ctx.Take(UxPlacement.Toolbar, UxPlacement.Inline);
        headActions.AddRange(ctx.Pending);
        ctx.Pending.Clear();

        var subtitle = ir?.Subtitle is { Length: > 0 } s ? s : screen.Purpose;
        var cls = "page-view" + (active ? " active" : string.Empty) + (screen.Pattern == UxPattern.Dashboard ? " dash" : string.Empty);
        var sb = new StringBuilder();
        sb.Append("<section class=\"").Append(cls).Append("\" data-view=\"").Append(E(screen.Name)).Append('"')
          .Append(" data-screen-id=\"").Append(E(screen.Id)).Append('"')
          .Append(" data-pattern=\"").Append(E(screen.Pattern)).Append('"')
          .Append(_kit.RolesAttr(screen.Audience)).Append(">\n");
        sb.Append(PageHead(screen.Name, subtitle, headActions, ctx));
        sb.Append(body);
        sb.Append("</section>\n");
        return sb.ToString();
    }

    /// <summary>
    /// Thân màn theo VÙNG của các khối (<see cref="PocBlockRegion"/>). Không khối nào ở cột phụ ⇒ các khối xếp dọc
    /// đúng thứ tự khai báo (bố cục một cột như mọi màn trước đây). Có ⇒ khối <c>top</c> trải ngang trên cùng, rồi
    /// lưới hai cột: <c>main</c> bên trái, <c>side</c> bên phải; trong mỗi vùng giữ thứ tự khai báo. Khối vẫn dựng
    /// theo thứ tự khai báo — hành động của § 6c chia cho khối nào nhận trước không đổi theo bố cục.
    /// </summary>
    private string RenderBody(IReadOnlyList<PocBlock> blocks, PocScreenContext ctx)
    {
        var rendered = blocks.Select(b => (Region: PocBlockRegions.Of(b), Html: RenderBlock(b, ctx))).ToList();
        if (!rendered.Any(r => r.Region == PocBlockRegion.Side && r.Html.Length > 0))
            return string.Concat(rendered.Select(r => r.Html));

        var sb = new StringBuilder();
        foreach (var top in rendered.Where(r => r.Region == PocBlockRegion.Top))
            sb.Append(top.Html);
        sb.Append("<div class=\"page-grid\">\n<div class=\"page-main\">\n");
        foreach (var main in rendered.Where(r => r.Region == PocBlockRegion.Main))
            sb.Append(main.Html);
        sb.Append("</div>\n<aside class=\"page-side\">\n");
        foreach (var side in rendered.Where(r => r.Region == PocBlockRegion.Side))
            sb.Append(side.Html);
        sb.Append("</aside>\n</div>\n");
        return sb.ToString();
    }

    private string PageHead(string title, string subtitle, List<UxAction> actions, PocScreenContext ctx)
    {
        var sb = new StringBuilder();
        sb.Append("<div class=\"page-head\"><div><h2>").Append(E(title)).Append("</h2>");
        if (!string.IsNullOrWhiteSpace(subtitle))
            sb.Append("<div class=\"page-sub\">").Append(E(subtitle)).Append("</div>");
        sb.Append("</div>");
        if (actions.Count > 0)
            sb.Append("<div class=\"page-actions\">").Append(_kit.ActionBar(actions, ctx, small: false)).Append("</div>");
        sb.Append("</div>\n");
        return sb.ToString();
    }

    private string RenderBlock(PocBlock block, PocScreenContext ctx)
    {
        var module = PocBlockCatalog.Find(block.Type);
        if (module == null)
            return string.Empty;
        var obj = _model.Object(block.Object) ?? (module.Info.ObjectBound ? ctx.Object : null);
        if (module.Info.ObjectBound && obj == null)
            return string.Empty;

        var id = module.Key(block, ctx);
        var html = module.Render(_kit, block, obj, ctx, id);
        if (html.Length == 0)
            return html;

        // Mô tả khối ĐÚNG như module đã dựng (cột/trường/bộ lọc/cỡ trang đã giải mặc định) — nguồn của đặc tả bàn giao.
        var shape = module.Shape(_kit, block, obj);
        _blocks.Add(new PocRenderedBlock(ctx.Screen.Name, id, block.Type, obj?.Name ?? string.Empty,
            shape.Fields, shape.Filters, shape.PageSize, shape.Groups, block, PocBlockRegions.Of(block)));
        // NEO của khối: ghi chú review (poc-annotator) và bản bàn giao gọi khối bằng đúng khoá này. Lớp
        // poc-block là display: contents — không tạo hộp bố cục, nên bọc thêm không đổi giao diện.
        return "<div class=\"poc-block\" data-poc-block=\"" + E(id) + "\" data-poc-block-type=\"" + E(block.Type) + "\">\n" + html + "</div>\n";
    }

    private static string E(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);
}
