using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;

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
    PocBlock Source);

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
/// </summary>
public sealed class PocSpecRenderer
{
    private readonly PocSpecModel _model;
    private readonly PocScreenSpec _spec;
    private readonly StringBuilder _modals = new();
    private readonly HashSet<string> _modalObjects = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _custom = new();
    private readonly List<string> _hooks = new();
    private readonly List<PocRenderedBlock> _blocks = new();
    private readonly List<string> _roles;

    private PocSpecRenderer(PocSpecModel model, PocScreenSpec spec)
    {
        _model = model;
        _spec = spec;
        _roles = model.Roles();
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
        sb.Append(_modals);
        sb.Append(DataIsland());

        var appName = _spec.AppName.Trim();
        return new PocSpecRendering(
            sb.ToString(),
            appName,
            firstLeaf.Length > 0 ? "Home > " + firstLeaf : "Home",
            nav,
            _roles.Count >= 2 ? _roles : Array.Empty<string>(),
            _custom,
            _hooks,
            _blocks);
    }

    // ---------------------------------------------------------------- màn hình

    private sealed class ScreenCtx
    {
        public required UxScreen Screen { get; init; }
        public required string Slug { get; init; }
        public UxObject? Object { get; init; }
        public required List<UxAction> Pending { get; init; }
        public int Counter;
        public int AlertCounter;

        public string NextId(string type) => $"{Slug}-{type}-{++Counter}";

        public List<UxAction> Take(params string[] placements)
        {
            var taken = Pending.Where(a => placements.Contains(a.Placement)).ToList();
            Pending.RemoveAll(taken.Contains);
            return taken;
        }
    }

    private string RenderScreen(UxScreen screen, PocScreen? ir, bool active)
    {
        var ctx = new ScreenCtx
        {
            Screen = screen,
            Slug = PocSpecModel.Slug(screen.Name),
            Object = _model.Object(screen.Object),
            Pending = screen.Actions.Where(a => !string.IsNullOrWhiteSpace(a.Label)).ToList()
        };

        var blocks = ir?.Blocks.Count > 0 ? ir.Blocks : PocSpecDefaults.BlocksFor(_model, screen);
        var body = new StringBuilder();
        foreach (var block in blocks)
            body.Append(RenderBlock(block, ctx));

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
          .Append(RolesAttr(screen.Audience)).Append(">\n");
        sb.Append(PageHead(screen.Name, subtitle, headActions, ctx));
        sb.Append(body);
        sb.Append("</section>\n");
        return sb.ToString();
    }

    private string PageHead(string title, string subtitle, List<UxAction> actions, ScreenCtx ctx)
    {
        var sb = new StringBuilder();
        sb.Append("<div class=\"page-head\"><div><h2>").Append(E(title)).Append("</h2>");
        if (!string.IsNullOrWhiteSpace(subtitle))
            sb.Append("<div class=\"page-sub\">").Append(E(subtitle)).Append("</div>");
        sb.Append("</div>");
        if (actions.Count > 0)
            sb.Append("<div class=\"page-actions\">").Append(ActionBar(actions, ctx, small: false)).Append("</div>");
        sb.Append("</div>\n");
        return sb.ToString();
    }

    private string RenderBlock(PocBlock block, ScreenCtx ctx)
    {
        var obj = _model.Object(block.Object) ?? (PocBlockType.ObjectBound.Contains(block.Type) ? ctx.Object : null);
        if (!PocBlockType.All.Contains(block.Type) || (PocBlockType.ObjectBound.Contains(block.Type) && obj == null))
            return string.Empty;

        var id = block.Type == PocBlockType.Alert ? AlertKey(block, ctx) : BlockId(block, ctx, IdKind(block.Type));
        var html = block.Type switch
        {
            PocBlockType.Table => Table(block, obj!, ctx, id),
            PocBlockType.ListDetail => ListDetail(block, obj!, ctx, id),
            PocBlockType.Form => PageForm(block, obj!, ctx, id),
            PocBlockType.Detail => Detail(block, obj!, ctx, id),
            PocBlockType.Board => Board(block, obj!, ctx, id),
            PocBlockType.Calendar => Calendar(block, obj!, ctx, id),
            PocBlockType.Library => Library(block, obj!, ctx, id),
            PocBlockType.Wizard => Wizard(block, obj!, ctx, id),
            PocBlockType.Kpis => Kpis(block, ctx, id),
            PocBlockType.Chart => Chart(block, ctx, id),
            PocBlockType.Tabs => Tabs(block, ctx, id),
            PocBlockType.Alert => Alert(block),
            PocBlockType.Custom => Custom(block, ctx, id),
            _ => string.Empty
        };
        if (html.Length == 0)
            return html;

        _blocks.Add(Describe(block, obj, ctx, id));
        // NEO của khối: ghi chú review (poc-annotator) và bản bàn giao gọi khối bằng đúng khoá này. Lớp
        // poc-block là display: contents — không tạo hộp bố cục, nên bọc thêm không đổi giao diện.
        return "<div class=\"poc-block\" data-poc-block=\"" + E(id) + "\" data-poc-block-type=\"" + E(block.Type) + "\">\n" + html + "</div>\n";
    }

    // Hậu tố của id tự đặt — giữ đúng các id đã có trước khi khối được neo (list-detail là "list").
    private static string IdKind(string type) => type == PocBlockType.ListDetail ? "list" : type;

    private string BlockId(PocBlock block, ScreenCtx ctx, string type)
    {
        var id = PocSpecModel.Slug(block.Id);
        var full = block.Id.Trim().Length > 0 ? $"{ctx.Slug}-{id}" : ctx.NextId(type);
        return full;
    }

    // Khối alert không có id trong HTML; khoá neo của nó đếm riêng để không xê dịch id tự đặt của các khối khác.
    private static string AlertKey(PocBlock block, ScreenCtx ctx) =>
        block.Id.Trim().Length > 0 ? $"{ctx.Slug}-{PocSpecModel.Slug(block.Id)}" : $"{ctx.Slug}-alert-{++ctx.AlertCounter}";

    // Mô tả khối ĐÚNG như bộ dựng đã dựng (cột/trường/bộ lọc/cỡ trang đã giải mặc định) — nguồn của đặc tả bàn giao.
    private PocRenderedBlock Describe(PocBlock block, UxObject? obj, ScreenCtx ctx, string id)
    {
        IReadOnlyList<string> fields = Array.Empty<string>();
        IReadOnlyList<string> filters = Array.Empty<string>();
        var pageSize = 0;
        IReadOnlyList<PocRenderedGroup> groups = Array.Empty<PocRenderedGroup>();
        switch (block.Type)
        {
            case PocBlockType.Table when obj != null:
            case PocBlockType.ListDetail when obj != null:
                var compact = block.Type == PocBlockType.ListDetail;
                fields = Columns(block, obj, compact);
                filters = FilterFields(block, obj).ToList();
                pageSize = PageSize(block, compact);
                break;
            case PocBlockType.Form when obj != null:
                fields = FormFieldNames(block, obj);
                break;
            case PocBlockType.Detail when obj != null:
                groups = block.Groups.Count > 0
                    ? block.Groups.Select(g => new PocRenderedGroup(g.Title, g.Fields.Where(f => PocSpecModel.Field(obj, f) != null).ToList())).ToList()
                    : new[] { new PocRenderedGroup("Details", DetailFields(block, obj)) };
                break;
            case PocBlockType.Wizard when obj != null:
                groups = block.Steps.Select(g => new PocRenderedGroup(g.Title, g.Fields.Where(f => PocSpecModel.Field(obj, f) != null).ToList())).ToList();
                break;
            case PocBlockType.Board or PocBlockType.Library or PocBlockType.Calendar when obj != null:
                fields = block.Columns.Where(c => PocSpecModel.Field(obj, c) != null).ToList();
                break;
        }
        return new PocRenderedBlock(ctx.Screen.Name, id, block.Type, obj?.Name ?? string.Empty, fields, filters, pageSize, groups, block);
    }

    // ---------------------------------------------------------------- bảng

    private string Table(PocBlock block, UxObject obj, ScreenCtx ctx, string id)
    {
        var sb = new StringBuilder();
        sb.Append(Toolbar(block, obj, ctx, id));
        sb.Append(BulkBar(ctx, id));
        sb.Append(TableMarkup(block, obj, ctx, id, compact: false));
        _hooks.Add($"'{ctx.Screen.Name}': table #{id} ({obj.Name}; rows tr[data-id])");
        return sb.ToString();
    }

    private string Toolbar(PocBlock block, UxObject obj, ScreenCtx ctx, string tableId)
    {
        var filterActions = ctx.Take(UxPlacement.Filter);
        var crud = _model.IsCrudManaged(obj);
        var search = filterActions.FirstOrDefault()?.Label ?? "Search " + Plural(obj.Name).ToLowerInvariant();
        var sb = new StringBuilder("<div class=\"toolbar\">");
        sb.Append("<div class=\"search-box\"><i class=\"bi bi-search\" aria-hidden=\"true\"></i><input class=\"form-control\" type=\"search\"")
          .Append(crud ? $" data-crud-search=\"{E(Entity(obj))}\"" : $" data-poc-search=\"#{tableId}\"")
          .Append(" placeholder=\"").Append(E(search)).Append("\" aria-label=\"").Append(E(search)).Append("\"></div>");
        foreach (var label in filterActions.Skip(1).Select(a => a.Label))
            sb.Append("<span class=\"visually-hidden\">").Append(E(label)).Append("</span>");
        foreach (var name in FilterFields(block, obj))
        {
            var field = PocSpecModel.Field(obj, name)!;
            sb.Append("<select class=\"form-select\" data-poc-filter=\"#").Append(tableId).Append("\" data-field=\"")
              .Append(E(FieldKey(field))).Append("\" aria-label=\"").Append(E(field.Name)).Append("\"><option value=\"\">All ")
              .Append(E(Plural(field.Name).ToLowerInvariant())).Append("</option>");
            foreach (var option in OptionsOf(field))
                sb.Append("<option>").Append(E(option)).Append("</option>");
            sb.Append("</select>");
        }
        // Bảng dữ liệu của shell (table.js) hiện nút này và các chip khi có bộ lọc / từ khoá đang bật.
        sb.Append("<button type=\"button\" class=\"btn btn-link btn-sm\" data-poc-clear=\"#").Append(tableId)
          .Append("\" data-no-toast hidden>Clear filters</button>");
        sb.Append("</div>\n");
        sb.Append("<div class=\"filter-chips\" data-chips-for=\"#").Append(tableId).Append("\" aria-label=\"Active filters\" hidden></div>\n");
        return sb.ToString();
    }

    private IEnumerable<string> FilterFields(PocBlock block, UxObject obj)
    {
        if (block.Filters.Count > 0)
            return block.Filters.Where(f => PocSpecModel.Field(obj, f) != null);
        var status = PocSpecModel.StatusField(obj);
        return status != null && OptionsOf(status).Count > 1 ? new[] { status.Name } : Array.Empty<string>();
    }

    private string BulkBar(ScreenCtx ctx, string tableId)
    {
        var bulk = ctx.Take(UxPlacement.Bulk);
        if (bulk.Count == 0)
            return string.Empty;
        ctx.Pending.Insert(0, new UxAction { Placement = "__bulk__", Label = tableId });
        var sb = new StringBuilder();
        sb.Append("<div class=\"bulk-bar\" data-bulk-for=\"#").Append(tableId).Append("\" hidden><span class=\"bulk-count\"></span>");
        foreach (var action in bulk)
            sb.Append(Button(action, ctx, small: true, extraClass: null));
        sb.Append("<button type=\"button\" class=\"btn btn-link btn-sm\" data-bulk-clear data-no-toast>Clear</button></div>\n");
        return sb.ToString();
    }

    private string TableMarkup(PocBlock block, UxObject obj, ScreenCtx ctx, string id, bool compact)
    {
        var bulk = ctx.Pending.FirstOrDefault(a => a.Placement == "__bulk__" && a.Label == id);
        if (bulk != null)
            ctx.Pending.Remove(bulk);
        var rowActions = ctx.Take(UxPlacement.Row);
        var crud = _model.IsCrudManaged(obj);
        var columns = Columns(block, obj, compact);
        var key = PocSpecModel.KeyField(obj);
        var title = PocSpecModel.TitleField(obj);
        var status = PocSpecModel.StatusField(obj);
        // Ô hai dòng (mã + tên) chỉ cho bảng tĩnh: engine CRUD giữ mỗi cột một giá trị để đổ lại vào form sửa.
        var mergeTitle = !crud && key != null && title != null && !columns.Contains(title.Name, StringComparer.OrdinalIgnoreCase);
        var records = Records(obj);
        var pageSize = PageSize(block, compact);

        // Trang dài (trên 15 dòng) cuộn trong khung của bảng, tiêu đề cột luôn hiện.
        var sb = new StringBuilder(pageSize > 15 ? "<div class=\"table-responsive table-scroll\">" : "<div class=\"table-responsive\">");
        sb.Append("<table class=\"table table-hover align-middle\" id=\"").Append(id).Append("\" data-poc-object=\"").Append(E(obj.Name))
          .Append("\" data-poc-entity=\"").Append(E(Entity(obj))).Append("\" data-page-size=\"").Append(pageSize).Append('"');
        if (crud)
        {
            sb.Append(" data-crud-table=\"").Append(E(Entity(obj))).Append('"');
            if (NeedsModal(obj, ctx.Screen))
                sb.Append(" data-crud-modal=\"#").Append(ModalId(obj)).Append('"');
            if (obj.IsCatalog && status != null && IsActiveInactive(status) && columns.Contains(status.Name, StringComparer.OrdinalIgnoreCase))
                sb.Append(" data-crud-status=\"").Append(E(FieldKey(status))).Append('"');
        }
        if (bulk != null)
            sb.Append(" data-bulk");
        sb.Append("><thead><tr>");
        if (bulk != null)
            sb.Append("<th class=\"check-col\"><input type=\"checkbox\" class=\"form-check-input\" data-bulk-all aria-label=\"Select all\"></th>");
        foreach (var column in columns)
        {
            var field = PocSpecModel.Field(obj, column);
            sb.Append("<th data-field=\"").Append(E(field != null ? FieldKey(field) : PocSpecModel.Camel(column))).Append('"')
              .Append(field != null && field == key && mergeTitle ? $" data-merge-title=\"{E(FieldKey(title!))}\"" : string.Empty)
              .Append(IsNumeric(field) ? " class=\"text-end\"" : string.Empty);
            // Mọi cột của một trường đều sắp xếp được (bấm lần nữa để đảo chiều) — chuẩn của bảng dữ liệu.
            if (field != null)
                sb.Append(" aria-sort=\"none\"><button type=\"button\" class=\"th-sort\" data-sort>").Append(E(field.Name))
                  .Append("<i class=\"bi bi-arrow-down-up\" aria-hidden=\"true\"></i></button></th>");
            else
                sb.Append('>').Append(E(column)).Append("</th>");
        }
        var hasActions = rowActions.Count > 0 || crud;
        if (hasActions)
        {
            sb.Append("<th data-actions class=\"text-end\"");
            if (crud)
                sb.Append(CrudActionAttrs(rowActions));
            sb.Append(">Actions");
            if (crud && ExtraRowActions(rowActions).Any())
                sb.Append("<template data-crud-row-extra>").Append(ActionBar(ExtraRowActions(rowActions).ToList(), ctx, small: true)).Append("</template>");
            // Bản mẫu nút của dòng cho runtime: dòng thêm lúc chạy (form tạo mới) mang đủ nút như dòng dựng sẵn.
            if (!crud && rowActions.Count > 0)
                sb.Append("<template data-poc-row-actions>").Append(ActionBar(rowActions, ctx, small: true)).Append("</template>");
            sb.Append("</th>");
        }
        sb.Append("</tr></thead><tbody>");

        if (records.Count == 0)
        {
            var span = columns.Count + (hasActions ? 1 : 0) + (bulk != null ? 1 : 0);
            sb.Append("<tr><td colspan=\"").Append(span).Append("\">")
              .Append(EmptyState("No " + Plural(obj.Name).ToLowerInvariant() + " yet", Plural(obj.Name) + " you add will show up here."))
              .Append("</td></tr>");
        }

        foreach (var record in records)
        {
            var rowId = RowId(obj, record);
            var state = status != null ? PocSpecModel.Raw(record, status.Name) : string.Empty;
            sb.Append("<tr data-id=\"").Append(E(rowId)).Append('"');
            if (state.Length > 0)
                sb.Append(" data-state=\"").Append(E(state)).Append('"');
            sb.Append('>');
            if (bulk != null)
                sb.Append("<td class=\"check-col\"><input type=\"checkbox\" class=\"form-check-input\" data-bulk-row aria-label=\"Select ").Append(E(rowId)).Append("\"></td>");
            foreach (var column in columns)
            {
                var field = PocSpecModel.Field(obj, column);
                var raw = field == null ? string.Empty : PocSpecModel.Raw(record, field.Name);
                sb.Append(IsNumeric(field) ? "<td class=\"text-end\">" : "<td>");
                if (field != null && field == key && mergeTitle)
                    sb.Append("<div class=\"cell-main\">").Append(E(raw)).Append("</div><div class=\"cell-sub\">")
                      .Append(E(PocSpecModel.Raw(record, title!.Name))).Append("</div>");
                else
                    sb.Append(Cell(obj, field, raw));
                sb.Append("</td>");
            }
            if (hasActions)
            {
                sb.Append("<td class=\"text-end text-nowrap\">");
                if (crud)
                    sb.Append(CrudRowButtons(rowActions, state));
                else
                    sb.Append(ActionBar(rowActions, ctx, small: true, state: state));
                sb.Append("</td>");
            }
            sb.Append("</tr>");
        }
        sb.Append("</tbody></table></div>\n");
        sb.Append(TableFoot(obj, id, records.Count, pageSize));
        return sb.ToString();
    }

    private const int MinPageSize = 5, MaxPageSize = 100;

    private static int PageSize(PocBlock block, bool compact) =>
        block.PageSize > 0 ? Math.Clamp(block.PageSize, MinPageSize, MaxPageSize) : compact ? 8 : 10;

    // Chân bảng: số kết quả (đúng ngay cả trước khi script chạy) + chỗ của thanh phân trang mà table.js vẽ.
    private static string TableFoot(UxObject obj, string tableId, int count, int pageSize)
    {
        var noun = (count == 1 ? obj.Name : Plural(obj.Name)).ToLowerInvariant();
        var text = count == 0 ? "No " + Plural(obj.Name).ToLowerInvariant() + " to show"
            : count > pageSize ? $"Showing 1–{pageSize} of {count} {noun}"
            : $"{count} {noun}";
        return new StringBuilder("<div class=\"table-foot\" data-pager-for=\"#").Append(tableId).Append("\"><span class=\"table-count\" aria-live=\"polite\">")
            .Append(E(text)).Append("</span><nav aria-label=\"").Append(E(Plural(obj.Name))).Append(" pages\"")
            .Append(count > pageSize ? string.Empty : " hidden").Append("><ul class=\"pagination pagination-sm mb-0\"></ul></nav></div>\n").ToString();
    }

    private List<string> Columns(PocBlock block, UxObject obj, bool compact)
    {
        var columns = block.Columns.Where(c => PocSpecModel.Field(obj, c) != null).ToList();
        if (columns.Count == 0)
            columns = PocSpecModel.DefaultColumns(obj);
        if (compact && block.Columns.Count == 0)
        {
            var key = PocSpecModel.KeyField(obj);
            var status = PocSpecModel.StatusField(obj);
            columns = new[] { key?.Name, status?.Name }.OfType<string>().ToList();
        }
        return columns;
    }

    // Nút của engine CRUD: sửa/xoá mang ĐÚNG nhãn § 6c qua thuộc tính của <th data-actions>; hành động khác của dòng
    // đi trong <template data-crud-row-extra> để engine nhân bản vào từng dòng nó vẽ lại.
    private string CrudActionAttrs(List<UxAction> rowActions)
    {
        var sb = new StringBuilder();
        var edit = rowActions.FirstOrDefault(a => IsKind(a, UxTaskKind.Edit));
        var delete = rowActions.FirstOrDefault(a => IsKind(a, UxTaskKind.Delete));
        if (edit != null) sb.Append(" data-crud-edit-label=\"").Append(E(edit.Label)).Append('"');
        if (delete != null) sb.Append(" data-crud-delete-label=\"").Append(E(delete.Label)).Append('"');
        var which = new List<string>();
        if (edit != null || rowActions.Count == 0) which.Add("edit");
        if (delete != null || rowActions.Count == 0) which.Add("delete");
        sb.Append(" data-crud-actions=\"").Append(string.Join(",", which)).Append('"');
        return sb.ToString();
    }

    private string CrudRowButtons(List<UxAction> rowActions, string state)
    {
        var sb = new StringBuilder();
        var extra = ExtraRowActions(rowActions).ToList();
        if (extra.Count > 0)
            sb.Append(ActionBar(extra, null, small: true, state: state));
        var edit = rowActions.FirstOrDefault(a => IsKind(a, UxTaskKind.Edit));
        var delete = rowActions.FirstOrDefault(a => IsKind(a, UxTaskKind.Delete));
        if (edit != null || rowActions.Count == 0)
            sb.Append("<button type=\"button\" class=\"btn btn-sm btn-link p-0 me-3\" data-crud-edit><i class=\"bi bi-pencil me-1\"></i>")
              .Append(E(edit?.Label ?? "Edit")).Append("</button>");
        if (delete != null || rowActions.Count == 0)
            sb.Append("<button type=\"button\" class=\"btn btn-sm btn-link p-0 text-danger\" data-crud-delete><i class=\"bi bi-trash me-1\"></i>")
              .Append(E(delete?.Label ?? "Delete")).Append("</button>");
        return sb.ToString();
    }

    private IEnumerable<UxAction> ExtraRowActions(List<UxAction> rowActions) =>
        rowActions.Where(a => !IsKind(a, UxTaskKind.Edit) && !IsKind(a, UxTaskKind.Delete));

    // ---------------------------------------------------------------- danh sách + chi tiết

    private string ListDetail(PocBlock block, UxObject obj, ScreenCtx ctx, string id)
    {
        var detailId = id + "-detail";
        var sb = new StringBuilder("<div class=\"split\"><div class=\"split-list\">");
        sb.Append(Toolbar(block, obj, ctx, id));
        sb.Append(BulkBar(ctx, id));
        sb.Append(TableMarkup(block, obj, ctx, id, compact: true));
        var first = Records(obj).FirstOrDefault();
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
                sb.Append("<div class=\"d-flex gap-2\" hidden>").Append(ActionBar(headActions, ctx, small: true)).Append("</div>");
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
            sb.Append("</div><div class=\"d-flex gap-2\">").Append(ActionBar(headActions, ctx, small: true, state: state)).Append("</div></div>");
            sb.Append("<div class=\"split-detail-body\"><h4>Details</h4>").Append(KeyValues(obj, DetailFields(block, obj), first)).Append("</div>");
        }
        sb.Append("</aside></div>\n");
        _hooks.Add($"'{ctx.Screen.Name}': list #{id} + detail #{detailId} (listen to 'poc:select')");
        return sb.ToString();
    }

    // ---------------------------------------------------------------- chi tiết

    private string Detail(PocBlock block, UxObject obj, ScreenCtx ctx, string id)
    {
        var record = Records(obj).FirstOrDefault();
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
            sb.Append("</div><div class=\"d-flex gap-2\">").Append(ActionBar(headActions, ctx, small: false, state: state)).Append("</div></div>\n");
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
              .Append(KeyValues(obj, fields, record)).Append("</div></div>");
        sb.Append("</div>");
        if (obj.States.Count > 0)
            sb.Append("<div class=\"col-lg-4\"><div class=\"card\"><div class=\"card-header\">History</div><div class=\"card-body\"><ul class=\"timeline\" id=\"")
              .Append(id).Append("-history\"><li class=\"is-muted\"><div class=\"tl-title\">")
              .Append(E(state.Length > 0 ? state : obj.States[0])).Append("</div><div class=\"tl-meta\">Current status</div></li></ul></div></div></div>");
        sb.Append("</div></div>\n");
        _hooks.Add($"'{ctx.Screen.Name}': detail #{id} (history list #{id}-history)");
        return sb.ToString();
    }

    private static string Steps(IReadOnlyList<string> states, string current)
    {
        var index = states.ToList().FindIndex(s => PocSpecModel.SameName(s, current));
        var rejected = PocStatusTone.Of(current) == PocStatusTone.Danger;
        var sb = new StringBuilder("<ol class=\"steps\" data-poc-steps>");
        for (var i = 0; i < states.Count; i++)
        {
            var cls = index < 0 ? string.Empty
                : i < index ? "done"
                : i == index ? (rejected ? "rejected" : "current")
                : string.Empty;
            sb.Append("<li").Append(cls.Length > 0 ? $" class=\"{cls}\"" : string.Empty).Append('>').Append(E(states[i])).Append("</li>");
        }
        sb.Append("</ol>\n");
        return sb.ToString();
    }

    private static List<string> DetailFields(PocBlock block, UxObject obj)
    {
        var fields = block.Fields.Where(f => PocSpecModel.Field(obj, f) != null).ToList();
        return fields.Count > 0 ? fields : obj.Fields.Select(f => f.Name).ToList();
    }

    private string KeyValues(UxObject obj, IEnumerable<string> fields, IReadOnlyDictionary<string, JsonElement> record)
    {
        var sb = new StringBuilder("<dl class=\"kv\">");
        foreach (var name in fields)
        {
            var field = PocSpecModel.Field(obj, name);
            if (field == null) continue;
            sb.Append("<dt>").Append(E(field.Name)).Append("</dt><dd data-field=\"").Append(E(FieldKey(field))).Append("\">")
              .Append(Cell(obj, field, PocSpecModel.Raw(record, field.Name), full: true)).Append("</dd>");
        }
        sb.Append("</dl>");
        return sb.ToString();
    }

    // ---------------------------------------------------------------- form

    private string PageForm(PocBlock block, UxObject obj, ScreenCtx ctx, string id)
    {
        var submit = ctx.Take(UxPlacement.DetailHeader, UxPlacement.Section)
            .Concat(ctx.Pending.Where(a => IsKind(a, UxTaskKind.Create) || IsKind(a, UxTaskKind.Edit)).ToList())
            .ToList();
        ctx.Pending.RemoveAll(submit.Contains);
        var sb = new StringBuilder("<div class=\"card\"><div class=\"card-body\">");
        sb.Append("<form id=\"").Append(id).Append("\" data-poc-form=\"").Append(E(Entity(obj))).Append("\" novalidate>");
        sb.Append(FormFields(obj, FormFieldNames(block, obj), id));
        sb.Append("<div class=\"d-flex justify-content-end gap-2 mt-4\"><button type=\"button\" class=\"btn btn-outline-secondary\" data-poc-cancel>Cancel</button>");
        if (submit.Count == 0)
            sb.Append("<button type=\"submit\" class=\"btn btn-primary\">Save</button>");
        foreach (var action in submit)
            sb.Append(SubmitButton(action));
        sb.Append("</div></form></div></div>\n");
        _hooks.Add($"'{ctx.Screen.Name}': form #{id} ({obj.Name})");
        return sb.ToString();
    }

    private static List<string> FormFieldNames(PocBlock block, UxObject obj)
    {
        var fields = block.Fields.Where(f => PocSpecModel.Field(obj, f) is { System: false }).ToList();
        return fields.Count > 0 ? fields : PocSpecModel.FormFields(obj).Select(f => f.Name).ToList();
    }

    private string FormFields(UxObject obj, IEnumerable<string> names, string idPrefix)
    {
        var sb = new StringBuilder("<div class=\"row g-3\">");
        foreach (var name in names)
        {
            var field = PocSpecModel.Field(obj, name);
            if (field == null || field.System) continue;
            sb.Append(PocSpecFields.Render(_model, obj, field, idPrefix, Records));
        }
        sb.Append("</div>");
        return sb.ToString();
    }

    private void EnsureModal(UxObject obj)
    {
        if (!_modalObjects.Add(obj.Name))
            return;
        var id = ModalId(obj);
        var crud = _model.IsCrudManaged(obj);
        var unique = obj.Fields.Where(f => f.Unique && !f.System).Select(FieldKey).ToList();
        var sb = _modals;
        sb.Append("<div class=\"modal fade\" id=\"").Append(id).Append("\" tabindex=\"-1\" aria-labelledby=\"").Append(id).Append("Title\" aria-hidden=\"true\">")
          .Append("<div class=\"modal-dialog modal-lg modal-dialog-centered modal-dialog-scrollable\"><div class=\"modal-content\">");
        sb.Append("<form novalidate").Append(crud ? $" data-crud-form=\"{E(Entity(obj))}\"" : $" data-poc-form=\"{E(Entity(obj))}\"");
        if (crud && unique.Count > 0)
            sb.Append(" data-crud-unique=\"").Append(E(string.Join(",", unique))).Append('"');
        sb.Append('>');
        sb.Append("<div class=\"modal-header\"><h5 class=\"modal-title\" id=\"").Append(id).Append("Title\" data-crud-title=\"").Append(E(obj.Name)).Append("\">")
          .Append(E(obj.Name)).Append("</h5><button type=\"button\" class=\"btn-close\" data-bs-dismiss=\"modal\" aria-label=\"Close\"></button></div>");
        sb.Append("<div class=\"modal-body\">").Append(FormFields(obj, PocSpecModel.FormFields(obj).Select(f => f.Name), id)).Append("</div>");
        sb.Append("<div class=\"modal-footer\"><button type=\"button\" class=\"btn btn-outline-secondary\" data-bs-dismiss=\"modal\">Cancel</button>")
          .Append("<button type=\"submit\" class=\"btn btn-primary\">Save</button></div>");
        sb.Append("</form></div></div></div>\n");
        _hooks.Add($"modal #{id} ({obj.Name} form{(crud ? ", CRUD engine" : string.Empty)})");
    }

    private bool NeedsModal(UxObject obj, UxScreen screen) =>
        _model.IsCrudManaged(obj)
        || screen.Actions.Any(a => a.Form == UxFormMode.Modal && (IsKind(a, UxTaskKind.Create) || IsKind(a, UxTaskKind.Edit)));

    // ---------------------------------------------------------------- kanban, lịch, thư viện, wizard

    private string Board(PocBlock block, UxObject obj, ScreenCtx ctx, string id)
    {
        var status = PocSpecModel.StatusField(obj);
        var columns = status != null ? OptionsOf(status) : obj.States;
        var records = Records(obj);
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
                    sb.Append("<div class=\"small text-muted\">").Append(E(field.Name)).Append(": ").Append(Cell(obj, field, PocSpecModel.Raw(record, field.Name))).Append("</div>");
                }
                if (rowActions.Count > 0)
                    sb.Append("<div class=\"d-flex gap-2 mt-2\">").Append(ActionBar(rowActions, ctx, small: true, state: column)).Append("</div>");
                sb.Append("</div>");
            }
            sb.Append("</div>");
        }
        if (rowActions.Count > 0)
            sb.Append("<template data-poc-row-actions>").Append(ActionBar(rowActions, ctx, small: true)).Append("</template>");
        sb.Append("</div>\n");
        if (rowActions.Count > 0 && records.Count == 0)
            sb.Append("<div hidden>").Append(ActionBar(rowActions, ctx, small: true)).Append("</div>");
        _hooks.Add($"'{ctx.Screen.Name}': board #{id} (cards .board-card[data-id])");
        return sb.ToString();
    }

    private string Calendar(PocBlock block, UxObject obj, ScreenCtx ctx, string id)
    {
        var dateField = obj.Fields.FirstOrDefault(f => f.Type is UxFieldType.Date or UxFieldType.DateTime);
        var status = PocSpecModel.StatusField(obj);
        var title = PocSpecModel.TitleField(obj) ?? PocSpecModel.KeyField(obj);
        var events = Records(obj)
            .Where(r => dateField != null && PocSpecModel.Raw(r, dateField.Name).Length >= 10)
            .Select(r => new Dictionary<string, string>
            {
                ["id"] = RowId(obj, r),
                ["date"] = PocSpecModel.Raw(r, dateField!.Name)[..10],
                ["title"] = title != null ? PocSpecModel.Raw(r, title.Name) : RowId(obj, r),
                ["tone"] = status != null ? PocStatusTone.Of(PocSpecModel.Raw(r, status.Name)) : PocStatusTone.Info
            })
            .ToList();
        var json = JsonSerializer.Serialize(new { events });
        _hooks.Add($"'{ctx.Screen.Name}': calendar #{id} (redraw with pocCalendar('#{id}', {{ events, onEventClick }}))");
        return "<div class=\"calendar\" id=\"" + id + "\" data-poc-object=\"" + E(obj.Name) + "\" data-poc-entity=\"" + E(Entity(obj))
               + "\" data-poc-date=\"" + E(dateField == null ? string.Empty : FieldKey(dateField)) + "\" data-calendar=\"" + E(json) + "\"></div>\n";
    }

    private string Library(PocBlock block, UxObject obj, ScreenCtx ctx, string id)
    {
        var filters = ctx.Take(UxPlacement.Filter);
        var open = ctx.Take(UxPlacement.Row).FirstOrDefault();
        var search = filters.FirstOrDefault()?.Label ?? "Search " + Plural(obj.Name).ToLowerInvariant();
        var key = PocSpecModel.KeyField(obj);
        var title = PocSpecModel.TitleField(obj) ?? key;
        var meta = block.Columns.Where(c => PocSpecModel.Field(obj, c) != null).ToList();
        if (meta.Count == 0)
            meta = obj.Fields.Where(f => f != key && f != title && f.Type is UxFieldType.Text or UxFieldType.Enum or UxFieldType.Reference).Take(2).Select(f => f.Name).ToList();
        var facet = FilterFields(block, obj).FirstOrDefault() is { } facetName ? PocSpecModel.Field(obj, facetName) : null;
        var records = Records(obj);

        var sb = new StringBuilder("<div class=\"library\" id=\"").Append(id).Append("\" data-poc-object=\"").Append(E(obj.Name))
            .Append("\" data-poc-entity=\"").Append(E(Entity(obj))).Append('"')
            .Append(facet != null ? $" data-poc-facet=\"{E(FieldKey(facet))}\"" : string.Empty).Append('>');
        if (facet != null)
        {
            var nodes = OptionsOf(facet).Select(o => new
            {
                id = o,
                label = o,
                count = records.Count(r => PocSpecModel.SameName(PocSpecModel.Raw(r, facet.Name), o))
            });
            sb.Append("<aside class=\"lib-facets\" aria-label=\"Filter by ").Append(E(facet.Name)).Append("\"><div class=\"lib-facets-head\"><span>")
              .Append(E(facet.Name)).Append("</span></div><div class=\"facet-tree\" id=\"").Append(id).Append("-tree\" data-tree=\"")
              .Append(E(JsonSerializer.Serialize(nodes))).Append("\"></div></aside>");
        }
        sb.Append("<div class=\"lib-main\"><div class=\"lib-bar\"><div class=\"search-box\"><i class=\"bi bi-search\" aria-hidden=\"true\"></i><input class=\"form-control\" type=\"search\" data-poc-search=\"#")
          .Append(id).Append("-grid\" placeholder=\"").Append(E(search)).Append("\" aria-label=\"").Append(E(search)).Append("\"></div><span class=\"lib-count\">")
          .Append(records.Count).Append(' ').Append(E(Plural(obj.Name))).Append("</span></div><div class=\"lib-chips\"></div><div class=\"lib-grid\" id=\"").Append(id).Append("-grid\">");
        if (records.Count == 0)
            sb.Append(EmptyState("No " + Plural(obj.Name).ToLowerInvariant() + " yet", "Published items appear here."));
        foreach (var record in records)
        {
            sb.Append("<button type=\"button\" class=\"lib-card\" data-id=\"").Append(E(RowId(obj, record))).Append('"');
            if (facet != null)
                sb.Append(" data-facet=\"").Append(E(PocSpecModel.Raw(record, facet.Name))).Append('"');
            if (open != null)
                sb.Append(" data-poc-action=\"").Append(E(open.Task)).Append('"');
            sb.Append("><span class=\"lib-card-title\">").Append(E(title != null ? PocSpecModel.Raw(record, title.Name) : RowId(obj, record))).Append("</span>");
            foreach (var name in meta)
                sb.Append("<span class=\"lib-card-meta\">").Append(E(PocSpecModel.Raw(record, name))).Append("</span>");
            sb.Append("<span class=\"lib-card-foot\"><span class=\"lib-card-link\">").Append(E(open?.Label ?? "View")).Append(" <i class=\"bi bi-arrow-right\"></i></span>");
            if (key != null && key != title)
                sb.Append("<span>").Append(E(PocSpecModel.Raw(record, key.Name))).Append("</span>");
            sb.Append("</span></button>");
        }
        if (records.Count == 0 && open != null)
            sb.Append("<span class=\"visually-hidden\">").Append(E(open.Label)).Append("</span>");
        sb.Append("</div></div></div>\n");
        _hooks.Add($"'{ctx.Screen.Name}': library #{id} (cards .lib-card[data-id] in #{id}-grid)");
        return sb.ToString();
    }

    private string Wizard(PocBlock block, UxObject obj, ScreenCtx ctx, string id)
    {
        var finish = ctx.Pending.FirstOrDefault(a => IsKind(a, UxTaskKind.Create) || IsKind(a, UxTaskKind.Edit))
                     ?? ctx.Pending.FirstOrDefault(a => a.Placement is UxPlacement.DetailHeader or UxPlacement.Section);
        if (finish != null)
            ctx.Pending.Remove(finish);
        var steps = block.Steps
            .Select(s => (s.Title, s.Hint, Fields: s.Fields.Where(f => PocSpecModel.Field(obj, f) is { System: false }).ToList()))
            .Where(s => s.Fields.Count > 0)
            .ToList();
        if (steps.Count == 0)
        {
            var all = PocSpecModel.FormFields(obj).Select(f => f.Name).ToList();
            var half = (all.Count + 1) / 2;
            steps.Add(("General", "The basics of the " + obj.Name.ToLowerInvariant() + ".", all.Take(half).ToList()));
            if (all.Count > half)
                steps.Add(("Details", "The remaining information.", all.Skip(half).ToList()));
        }
        var sb = new StringBuilder("<div class=\"card\"><div class=\"card-body\"><div class=\"wizard\" id=\"").Append(id).Append("\" data-poc-object=\"").Append(E(obj.Name))
            .Append("\" data-poc-entity=\"").Append(E(Entity(obj))).Append("\">");
        sb.Append("<ol class=\"steps wizard-steps\">");
        foreach (var step in steps)
            sb.Append("<li>").Append(E(step.Title)).Append("</li>");
        sb.Append("<li>Review &amp; Submit</li></ol>");
        var index = 0;
        foreach (var step in steps)
        {
            sb.Append("<div class=\"wizard-panel\"><h3>").Append(E(step.Title)).Append("</h3>");
            if (!string.IsNullOrWhiteSpace(step.Hint))
                sb.Append("<p class=\"wizard-hint\">").Append(E(step.Hint)).Append("</p>");
            sb.Append(FormFields(obj, step.Fields, $"{id}-s{++index}")).Append("</div>");
        }
        sb.Append("<div class=\"wizard-panel\"><h3>Review &amp; Submit</h3><p class=\"wizard-hint\">Check the information before you submit.</p><dl class=\"kv\" data-poc-review=\"#")
          .Append(id).Append("\"></dl></div>");
        sb.Append("<div class=\"wizard-foot\"><button type=\"button\" class=\"btn btn-outline-secondary\" data-wizard=\"back\">Back</button>")
          .Append("<button type=\"button\" class=\"btn btn-primary\" data-wizard=\"next\">Next</button>")
          .Append("<button type=\"button\" class=\"btn btn-primary\" data-wizard=\"finish\"")
          .Append(finish != null ? $" data-poc-action=\"{E(finish.Task)}\"" : string.Empty).Append('>')
          .Append(E(finish?.Label ?? "Submit")).Append("</button></div>");
        sb.Append("</div></div></div>\n");
        _hooks.Add($"'{ctx.Screen.Name}': wizard #{id} (pocWizard('#{id}', {{ validate, onStep, onFinish }}))");
        return sb.ToString();
    }

    // ---------------------------------------------------------------- dashboard

    private string Kpis(PocBlock block, ScreenCtx ctx, string id)
    {
        var sb = new StringBuilder("<div class=\"kpi-grid\" id=\"").Append(id).Append("\">");
        var n = 0;
        foreach (var kpi in block.Items)
        {
            var obj = _model.Object(kpi.Object);
            var value = obj == null ? null : Aggregate(obj, kpi.Where, kpi.Aggregate, kpi.Field);
            var tone = kpi.Tone is "good" or "warn" or "bad" ? " is-" + kpi.Tone : string.Empty;
            var metric = JsonSerializer.Serialize(new { @object = kpi.Object, where = kpi.Where, aggregate = NormalizeAggregate(kpi.Aggregate), field = kpi.Field, suffix = kpi.Suffix });
            sb.Append("<div class=\"kpi\"><div class=\"kpi-top\"><span class=\"kpi-label\">").Append(E(kpi.Label)).Append("</span><span class=\"kpi-icon").Append(tone)
              .Append("\"><i class=\"bi bi-").Append(Icon(kpi.Icon, "bar-chart")).Append("\"></i></span></div><div class=\"kpi-value\" id=\"").Append(id).Append('-').Append(++n)
              .Append("\" data-poc-metric=\"").Append(E(metric)).Append("\">").Append(E(FormatNumber(value) + kpi.Suffix)).Append("</div></div>");
        }
        sb.Append("</div>\n");
        return sb.ToString();
    }

    private string Chart(PocBlock block, ScreenCtx ctx, string id)
    {
        var section = TakeSection(block, ctx);
        var title = section?.Label ?? (block.Title.Length > 0 ? block.Title : "Chart");
        var obj = _model.Object(block.Object) ?? ctx.Object;
        var type = block.Chart is "line" or "area" or "bar" or "hbar" or "donut" ? block.Chart : "bar";
        object spec;
        if (obj != null && PocSpecModel.Field(obj, block.GroupBy) is { } group)
        {
            var records = Records(obj);
            var labels = group.Type == UxFieldType.Enum && group.Options.Count > 0
                ? group.Options.ToList()
                : records.Select(r => PocSpecModel.Raw(r, group.Name)).Where(v => v.Length > 0).Distinct().OrderBy(v => v, StringComparer.Ordinal).ToList();
            var data = labels.Select(l => Aggregate(obj, new Dictionary<string, string> { [group.Name] = l }, block.Aggregate, block.Field) ?? 0m).ToList();
            if (type == "hbar")
            {
                var ordered = labels.Zip(data).OrderByDescending(p => p.Second).ToList();
                labels = ordered.Select(p => p.First).ToList();
                data = ordered.Select(p => p.Second).ToList();
            }
            spec = new { type, labels, data, source = new { @object = obj.Name, groupBy = group.Name, aggregate = NormalizeAggregate(block.Aggregate), field = block.Field } };
        }
        else
        {
            spec = new { type, labels = Array.Empty<string>(), data = Array.Empty<decimal>() };
        }
        var width = block.Width is 4 or 6 or 8 or 12 ? block.Width : 6;
        _hooks.Add($"'{ctx.Screen.Name}': chart #{id} (redraw with pocChart('#{id}', spec))");
        return "<div class=\"row g-3 mb-3\"><div class=\"col-lg-" + width + "\"><div class=\"card chart-card h-100\"><div class=\"card-body\"><div class=\"chart-head\"><div><h3 class=\"chart-title\">"
               + E(title) + "</h3>" + (block.Subtitle.Length > 0 ? "<p class=\"chart-sub\">" + E(block.Subtitle) + "</p>" : string.Empty)
               + "</div></div><div id=\"" + id + "\" data-chart=\"" + E(JsonSerializer.Serialize(spec)) + "\"></div></div></div></div></div>\n";
    }

    private static UxAction? TakeSection(PocBlock block, ScreenCtx ctx)
    {
        var action = block.Task.Length > 0
            ? ctx.Pending.FirstOrDefault(a => PocSpecModel.SameName(a.Task, block.Task))
            : ctx.Pending.FirstOrDefault(a => a.Placement == UxPlacement.Section);
        if (action != null)
            ctx.Pending.Remove(action);
        return action;
    }

    private decimal? Aggregate(UxObject obj, IReadOnlyDictionary<string, string> where, string aggregate, string field)
    {
        var records = Records(obj).Where(r => where.All(w => PocSpecModel.SameName(PocSpecModel.Raw(r, w.Key), w.Value))).ToList();
        var mode = NormalizeAggregate(aggregate);
        if (mode == "count")
            return records.Count;
        var values = records.Select(r => PocSpecModel.Number(PocSpecModel.Raw(r, field))).OfType<decimal>().ToList();
        if (values.Count == 0)
            return 0;
        return mode == "sum" ? values.Sum() : Math.Round(values.Average(), 2);
    }

    private static string NormalizeAggregate(string? aggregate) =>
        aggregate?.Trim().ToLowerInvariant() is "sum" or "avg" ? aggregate.Trim().ToLowerInvariant() : "count";

    private static string FormatNumber(decimal? value) =>
        value == null ? "–" : value.Value.ToString(value.Value == decimal.Truncate(value.Value) ? "#,0" : "#,0.##", CultureInfo.InvariantCulture);

    // ---------------------------------------------------------------- danh mục (tab)

    private string Tabs(PocBlock block, ScreenCtx ctx, string id)
    {
        var objects = block.Objects.Select(_model.Object).OfType<UxObject>().ToList();
        if (objects.Count == 0 && ctx.Object != null)
            objects.Add(ctx.Object);
        var sb = new StringBuilder("<ul class=\"nav nav-tabs\" role=\"tablist\" id=\"").Append(id).Append("\">");
        for (var i = 0; i < objects.Count; i++)
        {
            var pane = id + "-" + PocSpecModel.Slug(objects[i].Name);
            sb.Append("<li class=\"nav-item\" role=\"presentation\"><button class=\"nav-link").Append(i == 0 ? " active" : string.Empty)
              .Append("\" data-bs-toggle=\"tab\" data-bs-target=\"#").Append(pane).Append("\" type=\"button\" role=\"tab\" data-no-toast>")
              .Append(E(objects[i].Name)).Append(" <span class=\"badge\" data-crud-count=\"").Append(E(Entity(objects[i]))).Append("\">")
              .Append(Records(objects[i]).Count).Append("</span></button></li>");
        }
        sb.Append("</ul><div class=\"tab-content\">");
        for (var i = 0; i < objects.Count; i++)
        {
            var obj = objects[i];
            var pane = id + "-" + PocSpecModel.Slug(obj.Name);
            EnsureModal(obj);
            var create = ctx.Pending.FirstOrDefault(a => IsKind(a, UxTaskKind.Create) && PocSpecModel.SameName(_model.Task(a.Task)?.Object, obj.Name));
            if (create != null)
                ctx.Pending.Remove(create);
            sb.Append("<div class=\"tab-pane fade").Append(i == 0 ? " show active" : string.Empty).Append("\" id=\"").Append(pane).Append("\" role=\"tabpanel\">");
            var search = "Search " + Plural(obj.Name).ToLowerInvariant();
            sb.Append("<div class=\"toolbar\"><div class=\"search-box\"><i class=\"bi bi-search\" aria-hidden=\"true\"></i><input class=\"form-control\" type=\"search\" data-crud-search=\"")
              .Append(E(Entity(obj))).Append("\" placeholder=\"").Append(E(search)).Append("\" aria-label=\"").Append(E(search)).Append("\"></div><div class=\"toolbar-end\">")
              .Append("<button type=\"button\" class=\"btn btn-primary\" data-crud-add=\"").Append(E(Entity(obj))).Append("\" data-bs-toggle=\"modal\" data-bs-target=\"#")
              .Append(ModalId(obj)).Append('"').Append(create != null ? $" data-poc-action=\"{E(create.Task)}\"" : string.Empty).Append("><i class=\"bi bi-plus-lg me-1\"></i>")
              .Append(E(create?.Label ?? "Add " + obj.Name)).Append("</button></div></div>");
            var tableBlock = new PocBlock { Type = PocBlockType.Table, Object = obj.Name };
            var rowActions = ctx.Pending.Where(a => a.Placement == UxPlacement.Row && PocSpecModel.SameName(_model.Task(a.Task)?.Object, obj.Name)).ToList();
            var others = ctx.Pending.Where(a => a.Placement == UxPlacement.Row && !rowActions.Contains(a)).ToList();
            ctx.Pending.RemoveAll(others.Contains);
            sb.Append(TableMarkup(tableBlock, obj, ctx, pane + "-table", compact: false));
            ctx.Pending.AddRange(others);
            sb.Append("</div>");
        }
        sb.Append("</div>\n");
        return sb.ToString();
    }

    // ---------------------------------------------------------------- khác

    private static string Alert(PocBlock block)
    {
        var tone = block.Tone is "success" or "warning" or "danger" ? block.Tone : "info";
        var icon = tone switch { "success" => "check-circle", "warning" => "exclamation-triangle", "danger" => "x-octagon", _ => "info-circle" };
        return "<div class=\"alert alert-" + tone + " d-flex gap-2\" role=\"alert\"><i class=\"bi bi-" + icon + "\" aria-hidden=\"true\"></i><div>" + E(block.Text) + "</div></div>\n";
    }

    private string Custom(PocBlock block, ScreenCtx ctx, string id)
    {
        _custom.Add($"'{ctx.Screen.Name}' #{id}: {block.Reason}");
        return "<div id=\"" + id + "\" data-poc-custom=\"" + E(block.Reason) + "\">" + PocSpecHtml.Sanitize(block.Html) + "</div>\n";
    }

    // ---------------------------------------------------------------- nút hành động

    private string ActionBar(List<UxAction> actions, ScreenCtx? ctx, bool small, string? state = null)
    {
        var visible = actions.Where(a => a.Prominence != UxProminence.Overflow).ToList();
        var overflow = actions.Where(a => a.Prominence == UxProminence.Overflow).ToList();
        var sb = new StringBuilder();
        // Nút chính đứng CUỐI cụm (quy ước đầu màn của prompt POC: mắt đọc trái → phải, kết thúc ở việc chính).
        foreach (var action in visible.OrderBy(a => a.Prominence == UxProminence.Primary ? 1 : 0))
            sb.Append(Button(action, ctx, small, null, state));
        if (overflow.Count > 0)
        {
            sb.Append("<div class=\"dropdown d-inline-block\"><button type=\"button\" class=\"btn ").Append(small ? "btn-sm " : string.Empty)
              .Append("btn-outline-secondary\" data-bs-toggle=\"dropdown\" aria-expanded=\"false\" aria-label=\"More actions\" data-no-toast><i class=\"bi bi-three-dots\"></i></button><ul class=\"dropdown-menu dropdown-menu-end\">");
            foreach (var action in overflow)
                sb.Append("<li>").Append(Button(action, ctx, small, "dropdown-item", state)).Append("</li>");
            sb.Append("</ul></div>");
        }
        return sb.ToString();
    }

    private string Button(UxAction action, ScreenCtx? ctx, bool small, string? extraClass, string? state = null)
    {
        var task = _model.Task(action.Task);
        var obj = _model.Object(task?.Object) ?? ctx?.Object;
        var kind = task?.Kind ?? string.Empty;
        var cls = extraClass ?? "btn " + (small ? "btn-sm " : string.Empty) + action.Prominence switch
        {
            UxProminence.Primary => "btn-primary",
            _ when kind == UxTaskKind.Delete => "btn-outline-danger",
            _ when kind == UxTaskKind.Transition && PocStatusTone.Of(task!.ToState) == PocStatusTone.Danger => "btn-outline-danger",
            _ when kind is UxTaskKind.Transition => "btn-outline-primary",
            _ => "btn-outline-secondary"
        };
        var sb = new StringBuilder("<button type=\"button\" class=\"").Append(cls).Append("\" data-poc-action=\"").Append(E(action.Task)).Append('"');
        if (kind.Length > 0)
            sb.Append(" data-poc-kind=\"").Append(kind).Append('"');
        if (obj != null)
            sb.Append(" data-poc-entity=\"").Append(E(Entity(obj))).Append('"');
        if (!string.IsNullOrWhiteSpace(action.WhenState))
        {
            sb.Append(" data-when=\"").Append(E(action.WhenState)).Append('"');
            if (state != null && !PocSpecModel.SameName(state, action.WhenState))
                sb.Append(" hidden");
        }
        if (task is { Kind: UxTaskKind.Transition })
            sb.Append(" data-from=\"").Append(E(task.FromState)).Append("\" data-to=\"").Append(E(task.ToState)).Append('"');

        if (obj != null && action.Form == UxFormMode.Modal && kind is UxTaskKind.Create or UxTaskKind.Edit or "")
        {
            EnsureModal(obj);
            if (kind == UxTaskKind.Create && _model.IsCrudManaged(obj))
                sb.Append(" data-crud-add=\"").Append(E(Entity(obj))).Append('"');
            sb.Append(" data-bs-toggle=\"modal\" data-bs-target=\"#").Append(ModalId(obj)).Append('"');
        }
        else if (obj != null && action.Form == UxFormMode.Page && _model.FormScreenFor(obj) is { } formScreen)
        {
            sb.Append(" data-no-toast data-poc-open=\"").Append(E(formScreen.Name)).Append("\" onclick=\"pocNavigate('").Append(E(JsString(formScreen.Name))).Append("')\"");
        }
        else if (obj != null && kind == UxTaskKind.View && _model.DetailScreenFor(obj) is { } detail && !PocSpecModel.SameName(detail.Name, ctx?.Screen.Name))
        {
            sb.Append(" data-no-toast data-poc-open=\"").Append(E(detail.Name)).Append("\" onclick=\"pocNavigate('").Append(E(JsString(detail.Name))).Append("')\"");
        }
        sb.Append('>');
        var icon = ActionIcon(kind);
        if (icon.Length > 0 && extraClass == null)
            sb.Append("<i class=\"bi bi-").Append(icon).Append(" me-1\" aria-hidden=\"true\"></i>");
        sb.Append(E(action.Label)).Append("</button>");
        return sb.ToString();
    }

    private string SubmitButton(UxAction action)
    {
        var task = _model.Task(action.Task);
        var kind = task?.Kind ?? string.Empty;
        return "<button type=\"submit\" class=\"btn " + (action.Prominence == UxProminence.Primary || IsKind(action, UxTaskKind.Create) ? "btn-primary" : "btn-outline-primary")
               + "\" data-poc-action=\"" + E(action.Task) + "\""
               + (kind.Length > 0 ? " data-poc-kind=\"" + kind + "\"" : string.Empty)
               + (task is { Kind: UxTaskKind.Transition } ? " data-to=\"" + E(task.ToState) + "\"" : string.Empty)
               + ">" + E(action.Label) + "</button>";
    }

    private static string ActionIcon(string kind) => kind switch
    {
        UxTaskKind.Create => "plus-lg",
        UxTaskKind.Edit => "pencil",
        UxTaskKind.Delete => "trash",
        UxTaskKind.Export => "download",
        UxTaskKind.Import => "upload",
        UxTaskKind.View => "eye",
        _ => string.Empty
    };

    private bool IsKind(UxAction action, string kind) => _model.Task(action.Task)?.Kind == kind;

    // ---------------------------------------------------------------- ô dữ liệu

    private string Cell(UxObject obj, UxField? field, string raw, bool full = false)
    {
        if (field == null || raw.Length == 0)
            return raw.Length == 0 ? "<span class=\"text-muted\">–</span>" : E(raw);
        if (PocSpecModel.StatusField(obj) == field)
            return Badge(raw);
        if (field.Type == UxFieldType.User)
            return "<span class=\"d-inline-flex align-items-center gap-2\"><span class=\"avatar\">" + E(Initials(raw)) + "</span>" + E(raw) + "</span>";
        if (field.Type == UxFieldType.LongText && !full && raw.Length > 80)
            return "<span title=\"" + E(raw) + "\">" + E(raw[..77].TrimEnd()) + "…</span>";
        if (field.Type == UxFieldType.File)
            return "<span class=\"d-inline-flex align-items-center gap-1\"><i class=\"bi bi-paperclip\" aria-hidden=\"true\"></i>" + E(raw) + "</span>";
        return E(PocSpecModel.Display(field, raw));
    }

    private static string Badge(string state) =>
        "<span class=\"badge text-bg-" + PocStatusTone.Of(state) + "\">" + E(state) + "</span>";

    private static string EmptyState(string title, string text) =>
        "<div class=\"empty-state\"><i class=\"bi bi-inbox\" aria-hidden=\"true\"></i><h3>" + E(title) + "</h3><p>" + E(text) + "</p></div>";

    private static string Initials(string name)
    {
        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            0 => "?",
            1 => parts[0][..Math.Min(2, parts[0].Length)].ToUpperInvariant(),
            _ => (parts[0][..1] + parts[^1][..1]).ToUpperInvariant()
        };
    }

    // ---------------------------------------------------------------- dữ liệu mẫu

    private List<IReadOnlyDictionary<string, JsonElement>> Records(UxObject obj)
    {
        foreach (var (name, records) in _spec.Data)
            if (PocSpecModel.SameName(name, obj.Name))
                return records.Select(r => (IReadOnlyDictionary<string, JsonElement>)r).ToList();
        return new List<IReadOnlyDictionary<string, JsonElement>>();
    }

    private static string RowId(UxObject obj, IReadOnlyDictionary<string, JsonElement> record)
    {
        var key = PocSpecModel.KeyField(obj);
        var raw = key == null ? string.Empty : PocSpecModel.Raw(record, key.Name);
        return raw.Length > 0 ? raw : "r" + StableHash(string.Join("|", record.Values.Select(v => v.GetRawText())));
    }

    // string.GetHashCode đổi theo từng tiến trình .NET — id dòng phải giữ nguyên giữa hai lần dựng (neo ghi chú,
    // script, UAT) nên dùng FNV-1a 32 bit.
    private static string StableHash(string text)
    {
        var hash = 2166136261u;
        foreach (var ch in text)
        {
            hash ^= ch;
            hash *= 16777619u;
        }
        return hash.ToString("x8", CultureInfo.InvariantCulture);
    }

    // Đảo dữ liệu mẫu cho runtime của shell và script nghiệp vụ: <template id="pocData"> (trơ — không chạy, không hiện)
    // chứa JSON { "<entity>": { name, key, title, status, states, tones, fields, records } }. Shell đọc bằng pocData()
    // và giữ trong pocStore, nên bảng, KPI, biểu đồ, chi tiết và script là MỘT nguồn dữ liệu — không gõ lại số liệu
    // trong JS. "fields" mang đủ siêu dữ liệu để runtime định dạng một ô hệt như bộ dựng (kiểu, đơn vị tiền, trường
    // trạng thái) và tạo bản ghi mới (trường hệ thống, khoá); "tones" là màu badge của từng trạng thái theo
    // PocStatusTone, để runtime không phải chép lại bảng từ khoá của nó.
    private string DataIsland()
    {
        var objects = new Dictionary<string, object>();
        foreach (var obj in _model.Blueprint.Objects)
        {
            var records = Records(obj);
            var key = PocSpecModel.KeyField(obj);
            var title = PocSpecModel.TitleField(obj);
            var status = PocSpecModel.StatusField(obj);
            var states = obj.States.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).ToList();
            if (status != null)
                foreach (var option in OptionsOf(status))
                    if (!states.Any(x => PocSpecModel.SameName(x, option)))
                        states.Add(option);
            objects[Entity(obj)] = new
            {
                name = obj.Name,
                plural = Plural(obj.Name),
                key = key == null ? null : FieldKey(key),
                title = title == null ? null : FieldKey(title),
                status = status == null ? null : FieldKey(status),
                states,
                tones = states.ToDictionary(x => x, PocStatusTone.Of, StringComparer.OrdinalIgnoreCase),
                fields = obj.Fields.Select(f => new
                {
                    key = FieldKey(f),
                    name = f.Name,
                    type = f.Type,
                    system = f.System,
                    required = f.Required,
                    unit = f.Type == UxFieldType.Money && f.Format.Trim().Length is > 0 and <= 4 ? f.Format.Trim() : null,
                    reference = f.Type == UxFieldType.Reference && _model.Object(f.Reference) is { } target ? Entity(target) : null
                }).ToList(),
                records = records.Select(r =>
                {
                    var row = new Dictionary<string, JsonElement>
                    {
                        ["id"] = JsonSerializer.SerializeToElement(RowId(obj, r))
                    };
                    foreach (var (fieldName, value) in r)
                    {
                        var field = PocSpecModel.Field(obj, fieldName);
                        row[field == null ? PocSpecModel.Camel(fieldName) : FieldKey(field)] = value;
                    }
                    return row;
                }).ToList()
            };
        }
        var json = JsonSerializer.Serialize(objects);
        return "<template id=\"pocData\" data-poc-data>" + E(json) + "</template>";
    }

    internal static List<string> OptionsOf(UxField field) =>
        field.Options.Where(o => !string.IsNullOrWhiteSpace(o)).Select(o => o.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    // ---------------------------------------------------------------- tên, id, encode

    /// <summary>Khoá của trường trong engine CRUD / thuộc tính data-field: camelCase của tên trường.</summary>
    public static string FieldKey(UxField field) => PocSpecModel.Camel(field.Name);

    /// <summary>Tên thực thể của engine CRUD cho một đối tượng.</summary>
    public static string Entity(UxObject obj) => PocSpecModel.Camel(obj.Name);

    public static string ModalId(UxObject obj) => PocSpecModel.Camel(obj.Name) + "FormModal";

    private string RolesAttr(IReadOnlyList<string> audience)
    {
        if (_roles.Count < 2 || audience.Count == 0 || audience.Any(BaseRole.Is))
            return string.Empty;
        var roles = audience.Where(a => _roles.Contains(a, StringComparer.OrdinalIgnoreCase)).ToList();
        if (roles.Count == 0 || roles.Count >= _roles.Count)
            return string.Empty;
        return " data-roles=\"" + E(string.Join(",", roles)) + "\"";
    }

    // Cột trạng thái của engine CRUD chỉ biết Active / Inactive (ngừng dùng một giá trị danh mục, không xoá).
    private static bool IsActiveInactive(UxField status) =>
        status.Options.Any(o => PocSpecModel.SameName(o, "Active")) && status.Options.Any(o => PocSpecModel.SameName(o, "Inactive"));

    private static bool IsNumeric(UxField? field) => field?.Type is UxFieldType.Number or UxFieldType.Money;

    internal static string Plural(string noun)
    {
        var n = noun.Trim();
        if (n.Length == 0) return n;
        if (n.EndsWith("s", StringComparison.OrdinalIgnoreCase) || n.EndsWith("data", StringComparison.OrdinalIgnoreCase)) return n;
        if (n.EndsWith("y", StringComparison.OrdinalIgnoreCase) && n.Length > 1 && !"aeiou".Contains(char.ToLowerInvariant(n[^2])))
            return n[..^1] + "ies";
        return n + "s";
    }

    private static string Icon(string? name, string fallback)
    {
        var s = (name ?? string.Empty).Trim().ToLowerInvariant();
        if (s.StartsWith("bi-", StringComparison.Ordinal)) s = s[3..];
        var clean = new string(s.Where(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-').ToArray()).Trim('-');
        return clean.Length == 0 ? fallback : clean;
    }

    private static string JsString(string s) => s.Replace("\\", "\\\\").Replace("'", "\\'");

    private static string E(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);
}
