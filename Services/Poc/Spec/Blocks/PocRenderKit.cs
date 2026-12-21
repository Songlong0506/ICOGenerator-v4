using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Requirements.Ux;
using static ICOGenerator.Services.Poc.Spec.PocSpecNames;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>
/// BỘ ĐỒ NGHỀ DÙNG CHUNG của các module khối: trạng thái của MỘT lượt dựng (bản thiết kế, đặc tả, modal đã sinh,
/// móc nối cho script, khối tự viết) + các mảnh giao diện mà nhiều khối cùng dùng — thanh công cụ và bảng dữ liệu,
/// cụm nút theo § 6c, ô dữ liệu, badge trạng thái, ô nhập theo bảng trường § 6e, trạng thái rỗng, đảo dữ liệu mẫu.
///
/// Mảnh nào chỉ MỘT loại khối dùng thì nằm trong module của khối đó, không ở đây. Thêm loại khối mới không phải sửa
/// lớp này, trừ khi khối mới cần một mảnh mà khối khác cũng sẽ dùng.
/// </summary>
internal sealed class PocRenderKit
{
    private readonly HashSet<string> _modalObjects = new(StringComparer.OrdinalIgnoreCase);

    public PocRenderKit(PocSpecModel model, PocScreenSpec spec)
    {
        Model = model;
        Spec = spec;
        Roles = model.Roles();
    }

    public PocSpecModel Model { get; }

    public PocScreenSpec Spec { get; }

    /// <summary>Modal form của các đối tượng (mỗi đối tượng một lần), nối sau các màn.</summary>
    public StringBuilder Modals { get; } = new();

    /// <summary>Khối tự viết (<c>custom</c>) — báo lại trong audit và cho người duyệt.</summary>
    public List<string> Custom { get; } = new();

    /// <summary>Móc nối cho script nghiệp vụ: phần tử nào, id gì, sự kiện nào.</summary>
    public List<string> Hooks { get; } = new();

    public List<string> Roles { get; }

    internal string Toolbar(PocBlock block, UxObject obj, PocScreenContext ctx, string tableId)
    {
        var filterActions = ctx.Take(UxPlacement.Filter);
        var crud = Model.IsCrudManaged(obj);
        var search = SearchPlaceholder(filterActions, obj);
        var sb = new StringBuilder("<div class=\"toolbar\">");
        sb.Append("<div class=\"search-box\"><i class=\"bi bi-search\" aria-hidden=\"true\"></i><input class=\"form-control\" type=\"search\"")
          .Append(crud ? $" data-crud-search=\"{E(Entity(obj))}\"" : $" data-poc-search=\"#{tableId}\"")
          .Append(" placeholder=\"").Append(E(search)).Append("\" aria-label=\"").Append(E(search)).Append("\"></div>");
        sb.Append(HiddenLabels(filterActions, search));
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

    /// <summary>
    /// Placeholder của ô tìm: nhãn tác vụ lọc đầu tiên CHỈ khi nó đọc như lời mời tìm ("Search posts", "Find a JD");
    /// còn lại "Search &lt;số nhiều&gt;". Ca gốc: E2E "Bosch Connect" — ô tìm của News Feed ghi "Browse Feed", của lời
    /// mời kết bạn ghi "View Received Requests": tên TÁC VỤ xem, không phải câu bảo người dùng gõ gì.
    /// </summary>
    internal static string SearchPlaceholder(IReadOnlyList<UxAction> filterActions, UxObject obj)
    {
        var first = filterActions.FirstOrDefault()?.Label?.Trim();
        return first is { Length: > 0 } && SearchWords.IsMatch(first) ? first : "Search " + Plural(obj.Name).ToLowerInvariant();
    }

    private static readonly System.Text.RegularExpressions.Regex SearchWords = new(
        @"^(search|find|look\s*up|filter|tìm|tra cứu|lọc)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// Nhãn các tác vụ lọc KHÔNG làm placeholder: chữ ẩn trên màn — cổng nhãn hành động của PocAudit và kịch bản UAT
    /// vẫn tìm thấy đúng nhãn thiết kế, người dùng không thấy một nút "Browse Feed" vô nghĩa.
    /// </summary>
    internal static string HiddenLabels(IEnumerable<UxAction> filterActions, string placeholder) =>
        string.Concat(filterActions.Where(a => !PocSpecModel.SameName(a.Label, placeholder))
            .Select(a => "<span class=\"visually-hidden\">" + E(a.Label) + "</span>"));

    internal IEnumerable<string> FilterFields(PocBlock block, UxObject obj)
    {
        if (block.Filters.Count > 0)
            return block.Filters.Where(f => PocSpecModel.Field(obj, f) != null);
        var status = PocSpecModel.StatusField(obj);
        return status != null && OptionsOf(status).Count > 1 ? new[] { status.Name } : Array.Empty<string>();
    }

    internal string BulkBar(PocScreenContext ctx, string tableId)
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

    internal string TableMarkup(PocBlock block, UxObject obj, PocScreenContext ctx, string id, bool compact)
    {
        var bulk = ctx.Pending.FirstOrDefault(a => a.Placement == "__bulk__" && a.Label == id);
        if (bulk != null)
            ctx.Pending.Remove(bulk);
        var rowActions = ctx.Take(UxPlacement.Row);
        var crud = Model.IsCrudManaged(obj) && !IsOverview(ctx.Screen);
        var rowBar = compact && !crud ? CompactRow(rowActions) : crud ? rowActions : CollapseRow(rowActions);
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
        var highlights = Highlights(block, obj);
        if (highlights.Count > 0)
            sb.Append(" data-highlights=\"").Append(E(JsonSerializer.Serialize(highlights.Select(h => new { field = FieldKey(h.Field), below = h.Rule.Below, above = h.Rule.Above, tone = h.Rule.Tone })))).Append('"');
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
        var hasActions = rowActions.Count > 0 || crud && DefaultCrud(rowActions, obj);
        if (hasActions || crud)
        {
            sb.Append("<th data-actions class=\"text-end\"").Append(hasActions ? string.Empty : " hidden");
            if (crud)
                sb.Append(CrudActionAttrs(rowActions, obj));
            sb.Append(">Actions");
            if (crud && ExtraRowActions(rowActions).Any())
                sb.Append("<template data-crud-row-extra>").Append(ActionBar(ExtraRowActions(rowActions).ToList(), ctx, small: true)).Append("</template>");
            // Bản mẫu nút của dòng cho runtime: dòng thêm lúc chạy (form tạo mới) mang đủ nút như dòng dựng sẵn.
            if (!crud && rowActions.Count > 0)
                sb.Append("<template data-poc-row-actions>").Append(ActionBar(rowBar, ctx, small: true)).Append("</template>");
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
                var cellTone = field == null ? null : ToneOf(highlights, field, raw);
                var cellClass = string.Join(" ", new[] { IsNumeric(field) ? "text-end" : null, cellTone == null ? null : "cell-tone-" + cellTone }.OfType<string>());
                sb.Append(cellClass.Length > 0 ? $"<td class=\"{cellClass}\">" : "<td>");
                if (field != null && field == key && mergeTitle)
                    sb.Append("<div class=\"cell-main\">").Append(E(raw)).Append("</div><div class=\"cell-sub\">")
                      .Append(E(PocSpecModel.Raw(record, title!.Name))).Append("</div>");
                else
                    sb.Append(Cell(obj, field, raw, resolveReference: !crud));
                sb.Append("</td>");
            }
            if (hasActions)
            {
                sb.Append("<td class=\"text-end text-nowrap\">");
                if (crud)
                    sb.Append(CrudRowButtons(rowActions, state, obj));
                else
                    sb.Append(ActionBar(rowBar, ctx, small: true, state: state));
                sb.Append("</td>");
            }
            sb.Append("</tr>");
        }
        sb.Append("</tbody></table></div>\n");
        sb.Append(TableFoot(obj, id, records.Count, pageSize));
        return sb.ToString();
    }

    /// <summary>Luật tô màu ngưỡng hợp lệ của khối bảng: trường số có thật, tone good|warn|bad, có ít nhất một ngưỡng.</summary>
    internal static List<(UxField Field, PocHighlight Rule)> Highlights(PocBlock block, UxObject obj) =>
        block.Highlights
            .Select(h => (Field: PocSpecModel.Field(obj, h.Field), Rule: h))
            .Where(h => h.Field != null && IsNumeric(h.Field) && h.Rule.Tone is "good" or "warn" or "bad" && (h.Rule.Below != null || h.Rule.Above != null))
            .Select(h => (h.Field!, h.Rule))
            .ToList();

    /// <summary>Màu của một ô theo luật ngưỡng (luật đầu tiên khớp thắng) — <c>table.js</c> (<c>ptHighlights</c>) tính y hệt.</summary>
    internal static string? ToneOf(List<(UxField Field, PocHighlight Rule)> highlights, UxField field, string raw)
    {
        if (highlights.Count == 0 || PocSpecModel.Number(raw) is not { } value)
            return null;
        foreach (var (f, rule) in highlights)
            if (f == field && (rule.Below == null || value < rule.Below) && (rule.Above == null || value >= rule.Above))
                return rule.Tone;
        return null;
    }

    private const int MinPageSize = 5, MaxPageSize = 100;

    internal static int PageSize(PocBlock block, bool compact) =>
        block.PageSize > 0 ? Math.Clamp(block.PageSize, MinPageSize, MaxPageSize) : compact ? 8 : 10;

    // Chân bảng: số kết quả (đúng ngay cả trước khi script chạy) + chỗ của thanh phân trang mà table.js vẽ.
    internal static string TableFoot(UxObject obj, string tableId, int count, int pageSize)
    {
        var noun = (count == 1 ? obj.Name : Plural(obj.Name)).ToLowerInvariant();
        var text = count == 0 ? "No " + Plural(obj.Name).ToLowerInvariant() + " to show"
            : count > pageSize ? $"Showing 1–{pageSize} of {count} {noun}"
            : $"{count} {noun}";
        return new StringBuilder("<div class=\"table-foot\" data-pager-for=\"#").Append(tableId).Append("\"><span class=\"table-count\" aria-live=\"polite\">")
            .Append(E(text)).Append("</span><nav aria-label=\"").Append(E(Plural(obj.Name))).Append(" pages\"")
            .Append(count > pageSize ? string.Empty : " hidden").Append("><ul class=\"pagination pagination-sm mb-0\"></ul></nav></div>\n").ToString();
    }

    internal List<string> Columns(PocBlock block, UxObject obj, bool compact)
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
    internal string CrudActionAttrs(List<UxAction> rowActions, UxObject obj)
    {
        var sb = new StringBuilder();
        var edit = rowActions.FirstOrDefault(a => IsKind(a, UxTaskKind.Edit));
        var delete = rowActions.FirstOrDefault(a => IsKind(a, UxTaskKind.Delete));
        if (edit != null) sb.Append(" data-crud-edit-label=\"").Append(E(edit.Label)).Append('"').Append(CrudRoles("edit", edit));
        if (delete != null) sb.Append(" data-crud-delete-label=\"").Append(E(delete.Label)).Append('"').Append(CrudRoles("delete", delete));
        var which = new List<string>();
        if (edit != null || DefaultCrud(rowActions, obj)) which.Add("edit");
        if (delete != null || DefaultCrud(rowActions, obj)) which.Add("delete");
        sb.Append(" data-crud-actions=\"").Append(string.Join(",", which)).Append('"');
        return sb.ToString();
    }

    // Vai của nút sửa/xoá do engine CRUD tự vẽ lại: engine chép sang data-poc-roles của nút (crud.js — crudActionsHtml).
    private string CrudRoles(string which, UxAction action)
    {
        var attr = RoleAttr(Model.Task(action.Task));
        return attr.Length == 0 ? string.Empty : attr.Replace(" data-poc-roles=", $" data-crud-{which}-roles=");
    }

    /// <summary>
    /// Sửa/Xoá mặc định khi bản thiết kế không đặt hành động nào trên dòng — CHỈ cho danh mục ứng dụng tự quản
    /// (<see cref="UxObject.IsCatalog"/>). Đối tượng nghiệp vụ không có vòng đời (sản lượng theo giờ, lần dừng máy) cũng
    /// đi engine CRUD, nhưng không ai có tác vụ sửa/xoá nó thì không được có nút: ca gốc E2E "MES Pushbelt" — mọi bảng
    /// Hourly Output / Downtime, cả trên dashboard, mang "Edit · Delete" mà không tác vụ nào đứng sau.
    /// </summary>
    private static bool DefaultCrud(List<UxAction> rowActions, UxObject obj) => rowActions.Count == 0 && obj.IsCatalog;

    internal string CrudRowButtons(List<UxAction> rowActions, string state, UxObject obj)
    {
        var sb = new StringBuilder();
        var extra = ExtraRowActions(rowActions).ToList();
        if (extra.Count > 0)
            sb.Append(ActionBar(extra, null, small: true, state: state));
        var edit = rowActions.FirstOrDefault(a => IsKind(a, UxTaskKind.Edit));
        var delete = rowActions.FirstOrDefault(a => IsKind(a, UxTaskKind.Delete));
        if (edit != null || DefaultCrud(rowActions, obj))
            sb.Append("<button type=\"button\" class=\"btn btn-sm btn-link p-0 me-3\" data-crud-edit").Append(edit == null ? string.Empty : RoleAttr(Model.Task(edit.Task)))
              .Append("><i class=\"bi bi-pencil me-1\"></i>").Append(E(edit?.Label ?? "Edit")).Append("</button>");
        if (delete != null || DefaultCrud(rowActions, obj))
            sb.Append("<button type=\"button\" class=\"btn btn-sm btn-link p-0 text-danger\" data-crud-delete").Append(delete == null ? string.Empty : RoleAttr(Model.Task(delete.Task)))
              .Append("><i class=\"bi bi-trash me-1\"></i>").Append(E(delete?.Label ?? "Delete")).Append("</button>");
        return sb.ToString();
    }

    /// <summary>
    /// Màn tổng quan / báo cáo: bảng trên đó CHỈ ĐỌC — không đi engine CRUD, không có nút sửa/xoá mặc định. Bảng của một
    /// màn tổng quan trả lời "đang thế nào", sửa dữ liệu thuộc màn làm việc của đối tượng.
    /// </summary>
    internal static bool IsOverview(UxScreen screen) => screen.Pattern is UxPattern.Dashboard or UxPattern.Report;

    internal IEnumerable<UxAction> ExtraRowActions(List<UxAction> rowActions) =>
        rowActions.Where(a => !IsKind(a, UxTaskKind.Edit) && !IsKind(a, UxTaskKind.Delete));

    internal static string Steps(IReadOnlyList<string> states, string current)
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

    internal static List<string> DetailFields(PocBlock block, UxObject obj)
    {
        var fields = block.Fields.Where(f => PocSpecModel.Field(obj, f) != null).ToList();
        return fields.Count > 0 ? fields : obj.Fields.Select(f => f.Name).ToList();
    }

    /// <summary>
    /// Khung "nhãn / giá trị" của một bản ghi. Trường đang TRỐNG mang <c>.kv-empty</c> và ẩn sau nút "Show N empty
    /// fields" — ca gốc: khung chi tiết của một đơn giữ hàng mới tạo có mười dòng "–" (Seller Confirmed At, Cancelled At,
    /// No-show Reported By…) đè lên năm dòng có nghĩa. Runtime (<c>rtFillDetail</c>) tính lại khi đổi bản ghi/trạng thái,
    /// nên trường vừa được điền (bước sau của quy trình) tự hiện ra.
    /// </summary>
    internal string KeyValues(UxObject obj, IEnumerable<string> fields, IReadOnlyDictionary<string, JsonElement> record)
    {
        var sb = new StringBuilder("<dl class=\"kv\">");
        var empty = 0;
        foreach (var name in fields)
        {
            var field = PocSpecModel.Field(obj, name);
            if (field == null) continue;
            var raw = PocSpecModel.Raw(record, field.Name);
            var mark = raw.Trim().Length == 0 ? " class=\"kv-empty\"" : string.Empty;
            if (mark.Length > 0) empty++;
            sb.Append("<dt").Append(mark).Append('>').Append(E(field.Name)).Append("</dt><dd").Append(mark).Append(" data-field=\"").Append(E(FieldKey(field))).Append("\">")
              .Append(Cell(obj, field, raw, full: true)).Append("</dd>");
        }
        sb.Append("</dl>");
        sb.Append("<button type=\"button\" class=\"btn btn-link btn-sm kv-toggle\" data-kv-toggle data-no-toast")
          .Append(empty == 0 ? " hidden" : string.Empty).Append('>').Append(KvToggleText(empty)).Append("</button>");
        return sb.ToString();
    }

    /// <summary>Chữ của nút trường trống — <c>runtime.js</c> (<c>rtKvEmpty</c>) viết y hệt.</summary>
    internal static string KvToggleText(int empty) => $"Show {empty} empty field{(empty == 1 ? "" : "s")}";

    internal static List<string> FormFieldNames(PocBlock block, UxObject obj)
    {
        var fields = block.Fields.Where(f => PocSpecModel.Field(obj, f) is { System: false }).ToList();
        return fields.Count > 0 ? fields : PocSpecModel.FormFields(obj).Select(f => f.Name).ToList();
    }

    internal string FormFields(UxObject obj, IEnumerable<string> names, string idPrefix)
    {
        var sb = new StringBuilder("<div class=\"row g-3\">");
        foreach (var name in names)
        {
            var field = PocSpecModel.Field(obj, name);
            if (field == null || field.System) continue;
            sb.Append(PocSpecFields.Render(Model, obj, field, idPrefix, Records));
        }
        sb.Append("</div>");
        return sb.ToString();
    }

    internal void EnsureModal(UxObject obj)
    {
        if (!_modalObjects.Add(obj.Name))
            return;
        var id = ModalId(obj);
        var crud = Model.IsCrudManaged(obj);
        var unique = obj.Fields.Where(f => f.Unique && !f.System).Select(FieldKey).ToList();
        var sb = Modals;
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
        Hooks.Add($"modal #{id} ({obj.Name} form{(crud ? ", CRUD engine" : string.Empty)})");
    }

    internal bool NeedsModal(UxObject obj, UxScreen screen) =>
        Model.IsCrudManaged(obj)
        || screen.Actions.Any(a => a.Form == UxFormMode.Modal && (IsKind(a, UxTaskKind.Create) || IsKind(a, UxTaskKind.Edit)));

    internal static UxAction? TakeSection(PocBlock block, PocScreenContext ctx)
    {
        var action = block.Task.Length > 0
            ? ctx.Pending.FirstOrDefault(a => PocSpecModel.SameName(a.Task, block.Task))
            : ctx.Pending.FirstOrDefault(a => a.Placement == UxPlacement.Section);
        if (action != null)
            ctx.Pending.Remove(action);
        return action;
    }

    internal decimal? Aggregate(UxObject obj, IReadOnlyDictionary<string, string> where, string aggregate, string field)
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

    internal static string NormalizeAggregate(string? aggregate) =>
        aggregate?.Trim().ToLowerInvariant() is "sum" or "avg" ? aggregate.Trim().ToLowerInvariant() : "count";

    internal static string FormatNumber(decimal? value) =>
        value == null ? "–" : value.Value.ToString(value.Value == decimal.Truncate(value.Value) ? "#,0" : "#,0.##", CultureInfo.InvariantCulture);

    // ---------------------------------------------------------------- nút hành động

    /// <summary>
    /// Hành động của một tác vụ mà MỌI người làm đều là hệ thống (<see cref="UxRoles.IsSystem"/>):
    /// tự hết hạn, tự nhắc, tự chuyển trạng thái. Không ai bấm nó, nên nó không được thành nút — ca gốc: chợ nội bộ
    /// có bốn nút "Auto-Expire Listing", "Auto-Mark Sold"… đứng đầu màn người mua, đè lên nút "Post Listing".
    /// Một KHỐI (<c>section</c>) mà hệ thống có tham gia cũng vậy: người dùng chỉ kích hoạt nó (bấm Submit), việc
    /// chặn/kiểm là của hệ thống — "Block Banned Keywords" (Employee + Hệ thống) không phải nút để bấm.
    /// </summary>
    internal bool IsAutomatic(UxAction action) =>
        Model.Task(action.Task) is { Actors.Count: > 0 } task
        && (task.Actors.All(UxRoles.IsSystem) || action.Placement == UxPlacement.Section && task.Actors.Any(a => a.Trim().Length > 0 && UxRoles.IsSystem(a)));

    /// <summary>
    /// Dải "Runs automatically" của một màn: mỗi luật hệ thống tự làm là một nhãn (kèm trạng thái nó áp dụng) —
    /// người xem demo vẫn thấy luật đang có hiệu lực, cổng nhãn hành động của PocAudit vẫn tìm thấy nhãn. Gập sẵn
    /// thành MỘT viên "Runs automatically N" (bấm mới mở): luật là thông tin cho người duyệt, không phải việc của người
    /// dùng màn — mở sẵn thì trên màn nhà của người mua (chợ, cửa hàng) dải nhãn hệ thống đứng chắn trước hàng hoá.
    /// </summary>
    internal static string AutoRules(IReadOnlyList<UxAction> actions)
    {
        if (actions.Count == 0)
            return string.Empty;
        var sb = new StringBuilder("<details class=\"auto-rules\" role=\"note\"><summary class=\"auto-rules-head\"><i class=\"bi bi-lightning-charge\" aria-hidden=\"true\"></i>Runs automatically<span class=\"auto-rules-count\">")
            .Append(actions.Count).Append("</span></summary><div class=\"auto-rules-list\">");
        foreach (var action in actions)
        {
            sb.Append("<span class=\"auto-rule\" data-poc-rule=\"").Append(E(action.Task)).Append("\">").Append(E(action.Label));
            if (!string.IsNullOrWhiteSpace(action.WhenState))
                sb.Append("<span class=\"auto-rule-when\">on ").Append(E(action.WhenState.Trim())).Append("</span>");
            sb.Append("</span>");
        }
        sb.Append("</div></details>\n");
        return sb.ToString();
    }

    /// <summary>
    /// Nút trên dòng của một danh sách HẸP (cột trái của list-detail): mọi hành động vào MỘT menu "…" — khung chi
    /// tiết bên phải chở đủ các nút đó (nút primary vẫn nổi bật) cho bản ghi đang chọn, như trang đơn hàng: dòng gọn,
    /// chi tiết có đủ việc. Ca gốc: danh sách đơn giữ hàng có ba–bốn nút dài mỗi dòng ("View Deal Chat &amp; Ratings",
    /// "Dispute No-show", "Resolve No-show Dispute"): cột nút rộng hơn cả danh sách, bị cắt ở mép bảng; giữ riêng nút
    /// primary trên dòng thì "Confirm Reservation" vẫn đủ rộng để đè lên cột trạng thái.
    /// </summary>
    internal static List<UxAction> CompactRow(List<UxAction> actions) =>
        actions.Select(a => new UxAction
        {
            Task = a.Task, Label = a.Label, Placement = a.Placement, Prominence = UxProminence.Overflow, WhenState = a.WhenState, Form = a.Form
        }).ToList();

    /// <summary>
    /// Nút trên dòng của một bảng RỘNG: tới hai nút thì để nguyên; nhiều hơn thì chỉ nút primary (không có thì nút đầu)
    /// đứng trên dòng, phần còn lại vào menu "…". Ca gốc E2E "MES Pushbelt": First Sample List có ba nút dài mỗi dòng
    /// ("Record Failed Parameters", "Inspect First Sample", "Record Rework") — cột Actions dính mép phải nuốt mất cột
    /// Line ("ELE", "RIN") và cột Result.
    /// </summary>
    internal static List<UxAction> CollapseRow(List<UxAction> actions)
    {
        if (actions.Count(a => a.Prominence != UxProminence.Overflow) <= 2)
            return actions;
        var keep = actions.FirstOrDefault(a => a.Prominence == UxProminence.Primary) ?? actions[0];
        return actions.Select(a => a == keep ? a : new UxAction
        {
            Task = a.Task, Label = a.Label, Placement = a.Placement, Prominence = UxProminence.Overflow, WhenState = a.WhenState, Form = a.Form
        }).ToList();
    }

    internal string ActionBar(List<UxAction> actions, PocScreenContext? ctx, bool small, string? state = null)
    {
        var visible = actions.Where(a => a.Prominence != UxProminence.Overflow).ToList();
        var overflow = actions.Where(a => a.Prominence == UxProminence.Overflow).ToList();
        var sb = new StringBuilder();
        // Nút chính đứng CUỐI cụm (quy ước đầu màn của prompt POC: mắt đọc trái → phải, kết thúc ở việc chính).
        foreach (var action in visible.OrderBy(a => a.Prominence == UxProminence.Primary ? 1 : 0))
            sb.Append(Button(action, ctx, small, null, state));
        if (overflow.Count > 0)
        {
            // Menu không còn mục nào hợp trạng thái của bản ghi thì ẩn luôn nút "…" (runtime giữ đúng điều đó — rtApplyWhen).
            var none = state != null && overflow.All(a => !string.IsNullOrWhiteSpace(a.WhenState) && !PocSpecModel.SameName(state, a.WhenState));
            sb.Append("<div class=\"dropdown d-inline-block\"").Append(none ? " hidden" : string.Empty).Append("><button type=\"button\" class=\"btn ").Append(small ? "btn-sm " : string.Empty)
              .Append("btn-outline-secondary\" data-bs-toggle=\"dropdown\" aria-expanded=\"false\" aria-label=\"More actions\" data-no-toast><i class=\"bi bi-three-dots\"></i></button><ul class=\"dropdown-menu dropdown-menu-end\">");
            foreach (var action in overflow)
                sb.Append("<li>").Append(Button(action, ctx, small, "dropdown-item", state)).Append("</li>");
            sb.Append("</ul></div>");
        }
        return sb.ToString();
    }

    internal string Button(UxAction action, PocScreenContext? ctx, bool small, string? extraClass, string? state = null)
    {
        var task = Model.Task(action.Task);
        var obj = Model.Object(task?.Object) ?? ctx?.Object;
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
        sb.Append(RoleAttr(task));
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
            if (kind == UxTaskKind.Create && Model.IsCrudManaged(obj))
                sb.Append(" data-crud-add=\"").Append(E(Entity(obj))).Append('"');
            sb.Append(" data-bs-toggle=\"modal\" data-bs-target=\"#").Append(ModalId(obj)).Append('"');
        }
        else if (obj != null && action.Form == UxFormMode.Page && Model.FormScreenFor(obj) is { } formScreen)
        {
            sb.Append(" data-no-toast data-poc-open=\"").Append(E(formScreen.Name)).Append("\" onclick=\"pocNavigate('").Append(E(JsString(formScreen.Name))).Append("')\"");
        }
        else if (obj != null && kind == UxTaskKind.View && Model.DetailScreenFor(obj) is { } detail && !PocSpecModel.SameName(detail.Name, ctx?.Screen.Name))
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

    /// <summary>
    /// Thuộc tính <c>data-poc-roles</c> của một nút: các vai VIEW AS LÀM được tác vụ đó (người làm của tác vụ trên bản
    /// thiết kế), mỗi vai một khoá <see cref="RoleKey"/> cách nhau dấu cách — <c>roles.js</c> ẩn nút bằng MỘT luật CSS
    /// <c>[data-poc-roles]:not([data-poc-roles~="&lt;vai&gt;"])</c> nên dòng runtime vẽ lại cũng theo, không cần script.
    /// Trước đây chỉ mục menu mang vai: ca gốc E2E "MES Pushbelt" — Operator mở First Sample List thấy đủ nút của QC
    /// ("Inspect First Sample", "Record Decision") dù bảng phân quyền chỉ cho QC. Không gắn (mọi vai thấy) khi: tác vụ
    /// có vai nền (Employee — mọi người), mọi vai đều làm được, hoặc không người làm nào khớp vai VIEW AS (mở thay vì
    /// giấu nút với tất cả vì một tên vai lệch).
    /// </summary>
    internal string RoleAttr(UxTask? task)
    {
        if (task == null || Roles.Count < 2 || task.Actors.Any(BaseRole.Is))
            return string.Empty;
        var allowed = Roles.Where(r => task.Actors.Any(a => !UxRoles.IsSystem(a) && PocSpecModel.SameName(a, r))).ToList();
        if (allowed.Count == 0 || allowed.Count == Roles.Count)
            return string.Empty;
        return " data-poc-roles=\"" + E(string.Join(" ", allowed.Select(RoleKey))) + "\"";
    }

    /// <summary>Khoá vai trong <c>data-poc-roles</c>: chữ thường, khoảng trắng thành "-". <c>roles.js</c> (<c>roleToken</c>) tính y hệt.</summary>
    internal static string RoleKey(string role) =>
        System.Text.RegularExpressions.Regex.Replace(role.Trim().ToLowerInvariant(), @"\s+", "-").Replace("\"", string.Empty).Replace("\\", string.Empty);

    internal string SubmitButton(UxAction action)
    {
        var task = Model.Task(action.Task);
        var kind = task?.Kind ?? string.Empty;
        return "<button type=\"submit\" class=\"btn " + (action.Prominence == UxProminence.Primary || IsKind(action, UxTaskKind.Create) ? "btn-primary" : "btn-outline-primary")
               + "\" data-poc-action=\"" + E(action.Task) + "\""
               + (kind.Length > 0 ? " data-poc-kind=\"" + kind + "\"" : string.Empty)
               + (task is { Kind: UxTaskKind.Transition } ? " data-to=\"" + E(task.ToState) + "\"" : string.Empty)
               + ">" + E(action.Label) + "</button>";
    }

    internal static string ActionIcon(string kind) => kind switch
    {
        UxTaskKind.Create => "plus-lg",
        UxTaskKind.Edit => "pencil",
        UxTaskKind.Delete => "trash",
        UxTaskKind.Export => "download",
        UxTaskKind.Import => "upload",
        UxTaskKind.View => "eye",
        _ => string.Empty
    };

    internal bool IsKind(UxAction action, string kind) => Model.Task(action.Task)?.Kind == kind;

    // ---------------------------------------------------------------- ô dữ liệu

    /// <param name="resolveReference">
    /// false cho bảng của engine CRUD: engine lấy innerHTML của ô làm bản ghi rồi đổ chữ của nó vào form sửa, nên ô
    /// tham chiếu phải giữ đúng một giá trị.
    /// </param>
    internal string Cell(UxObject obj, UxField? field, string raw, bool full = false, bool resolveReference = true)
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
        if (resolveReference && field.Type == UxFieldType.Reference && ReferenceTitle(field, raw) is { } title)
            return "<span class=\"ref-cell\">" + E(title) + "<span class=\"ref-key\">" + E(raw) + "</span></span>";
        return E(PocSpecModel.Display(field, raw));
    }

    /// <summary>
    /// Tên của bản ghi mà một giá trị tham chiếu trỏ tới, khi dữ liệu mẫu ghi tham chiếu bằng MÃ (khoá) của bản ghi
    /// đích và bản ghi đó có tên khác mã — ô hiện tên, mã nhỏ bên dưới. Ca gốc: cột "Listing" của danh sách đơn giữ
    /// hàng chỉ có LST-001, LST-012… — người mua phải nhớ mã từng món. <c>null</c> ⇒ hiện giá trị như cũ.
    /// <c>runtime.js</c> (<c>rtRefTitle</c>) tính y hệt.
    /// </summary>
    internal string? ReferenceTitle(UxField field, string raw)
    {
        if (Model.Object(field.Reference) is not { } target)
            return null;
        var key = PocSpecModel.KeyField(target);
        var title = PocSpecModel.TitleField(target);
        // Chỉ khi khoá là MÃ do hệ thống sinh (LST-001): khoá người đặt ("Ca 1 (06:00–14:00)") vốn đã là tên đọc được.
        if (key is not { System: true } || title == null || key == title)
            return null;
        var hit = Records(target).FirstOrDefault(r => PocSpecModel.SameName(PocSpecModel.Raw(r, key.Name), raw));
        var text = hit == null ? string.Empty : PocSpecModel.Raw(hit, title.Name);
        return text.Trim().Length == 0 || PocSpecModel.SameName(text, raw) ? null : text;
    }

    internal static string Badge(string state) =>
        "<span class=\"badge text-bg-" + PocStatusTone.Of(state) + "\">" + E(state) + "</span>";

    internal static string EmptyState(string title, string text) =>
        "<div class=\"empty-state\"><i class=\"bi bi-inbox\" aria-hidden=\"true\"></i><h3>" + E(title) + "</h3><p>" + E(text) + "</p></div>";

    internal static string Initials(string name)
    {
        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            0 => "?",
            1 => parts[0][..Math.Min(2, parts[0].Length)].ToUpperInvariant(),
            _ => (parts[0][..1] + parts[^1][..1]).ToUpperInvariant()
        };
    }

    // ---------------------------------------------------------------- khối vẽ bản ghi thành hình

    /// <summary>
    /// THANH CHỌN dưới một khối vẽ bản ghi thành hình (cây, dòng thời gian, sơ đồ quan hệ): ở đó không có dòng nào
    /// để mang nút trên dòng, nên bấm một nút/thanh là CHỌN bản ghi, và thanh này hiện bản ghi đang chọn kèm các
    /// hành động <c>row</c> của § 6c (nút <c>when</c> theo trạng thái của bản ghi) và nút Open (khi thiết kế không
    /// có hành động xem). Thanh là một <c>[data-id]</c> nên runtime chạy các nút đó trên đúng bản ghi đang chọn như
    /// trên một dòng của bảng; ẩn cho tới khi có bản ghi được chọn (<c>scripts/kit-viz.js</c>).
    /// </summary>
    internal string SelectionBar(string forId, List<UxAction> rowActions, PocScreenContext ctx)
    {
        var sb = new StringBuilder("<div class=\"viz-selection\" data-viz-for=\"").Append(E(forId)).Append("\" hidden>")
            .Append("<div class=\"viz-sel-main\"><div class=\"viz-sel-title\"></div><div class=\"viz-sel-sub\"></div></div>")
            .Append("<div class=\"viz-sel-actions\">");
        if (rowActions.Count > 0)
            sb.Append(ActionBar(rowActions, ctx, small: true));
        if (!rowActions.Any(a => IsKind(a, UxTaskKind.View)))
            sb.Append("<button type=\"button\" class=\"btn btn-sm btn-outline-secondary\" data-viz-open data-no-toast><i class=\"bi bi-box-arrow-up-right\" aria-hidden=\"true\"></i> Open</button>");
        sb.Append("</div><button type=\"button\" class=\"btn-close\" data-viz-clear data-no-toast aria-label=\"Clear selection\"></button></div>\n");
        return sb.ToString();
    }

    /// <summary>
    /// Id (<see cref="RowId"/>) của bản ghi mà một giá trị tham chiếu trỏ tới — dữ liệu mẫu ghi tham chiếu bằng tên
    /// hoặc mã của bản ghi đích (như ô chọn trên form). <c>null</c> ⇒ giá trị trống hoặc không khớp bản ghi nào.
    /// </summary>
    internal string? ReferencedId(UxObject target, string raw) => ReferencedId(RecordsOf(Spec, target), target, raw);

    internal static string? ReferencedId(IEnumerable<IReadOnlyDictionary<string, JsonElement>> records, UxObject target, string raw)
    {
        if (raw.Trim().Length == 0)
            return null;
        var title = PocSpecModel.TitleField(target);
        var key = PocSpecModel.KeyField(target);
        var hit = records.FirstOrDefault(r =>
            (title != null && PocSpecModel.SameName(PocSpecModel.Raw(r, title.Name), raw))
            || (key != null && PocSpecModel.SameName(PocSpecModel.Raw(r, key.Name), raw)));
        return hit == null ? null : RowId(target, hit);
    }

    /// <summary>Chữ chính của một bản ghi trên hình (tên, không có thì mã).</summary>
    internal static string Label(UxObject obj, IReadOnlyDictionary<string, JsonElement> record)
    {
        var title = PocSpecModel.TitleField(obj);
        var text = title != null ? PocSpecModel.Raw(record, title.Name) : string.Empty;
        return text.Length > 0 ? text : RowId(obj, record);
    }

    /// <summary>
    /// Trường hiện thành dòng phụ trên một nút/thanh: các cột khối khai báo (đúng tên trường), không thì tối đa
    /// <paramref name="max"/> trường ngắn đáng nhìn — người, lựa chọn, chữ ngắn — trừ khoá, tên, trạng thái và các
    /// trường hình đã thể hiện (<paramref name="shown"/>: trường cha, ngày của thanh…).
    ///
    /// <para>
    /// Người do HỆ THỐNG ghi (người duyệt, người sửa cuối…) là vết kiểm toán, không phải thông tin của thẻ — ca gốc:
    /// thẻ tin rao hiện "Reviewed By" ngay dưới giá, người xem tưởng đó là người bán. Chỉ người TẠO bản ghi (cũng do
    /// hệ thống ghi) được giữ, và đứng trước các trường người khác.
    /// </para>
    /// </summary>
    internal static List<string> CardFields(UxObject obj, IReadOnlyList<string> declared, IEnumerable<UxField?> shown, int max = 2)
    {
        if (declared.Count > 0)
            return declared.Select(c => PocSpecModel.Field(obj, c)?.Name).Where(n => n != null).Select(n => n!).ToList();
        var skip = new HashSet<UxField?>(shown) { PocSpecModel.KeyField(obj), PocSpecModel.TitleField(obj), PocSpecModel.StatusField(obj) };
        return obj.Fields
            .Where(f => !skip.Contains(f) && f.Type is UxFieldType.User or UxFieldType.Enum or UxFieldType.Text or UxFieldType.Reference)
            .Where(f => !(f.Type == UxFieldType.User && f.System && !IsCreator(f)))
            .OrderBy(f => f.Type == UxFieldType.Text ? 1 : 0)
            .ThenBy(f => IsCreator(f) ? 0 : 1)
            .Take(max)
            .Select(f => f.Name)
            .ToList();
    }

    /// <summary>
    /// Trường người là người TẠO / chủ bản ghi — theo tên trường (tiếng Anh Title Case như mô hình dữ liệu đặt):
    /// "Created By", "Posted By", "Seller", "Owner", "Requester"…
    /// </summary>
    internal static bool IsCreator(UxField field) =>
        field.Type == UxFieldType.User && CreatorName.IsMatch(field.Name);

    private static readonly System.Text.RegularExpressions.Regex CreatorName = new(
        @"\b(created|posted|submitted|requested|raised|reported|uploaded|owner|seller|author|requester|creator|applicant)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Các dòng phụ (chữ thường, chưa encode) của một bản ghi trên hình: giá trị đã định dạng của các trường.</summary>
    internal static List<string> SubLines(UxObject obj, IReadOnlyDictionary<string, JsonElement> record, IEnumerable<string> fields) =>
        fields.Select(name => PocSpecModel.Field(obj, name))
            .Where(f => f != null)
            .Select(f => PocSpecModel.Display(f, PocSpecModel.Raw(record, f!.Name)))
            .Where(v => v.Length > 0)
            .ToList();

    // ---------------------------------------------------------------- dữ liệu mẫu

    internal List<IReadOnlyDictionary<string, JsonElement>> Records(UxObject obj) => RecordsOf(Spec, obj);

    /// <summary>Bản ghi mẫu của một đối tượng trong đặc tả (validator dùng chung, không cần bộ dựng).</summary>
    internal static List<IReadOnlyDictionary<string, JsonElement>> RecordsOf(PocScreenSpec spec, UxObject obj)
    {
        foreach (var (name, records) in spec.Data)
            if (PocSpecModel.SameName(name, obj.Name))
                return records.Select(r => (IReadOnlyDictionary<string, JsonElement>)r).ToList();
        return new List<IReadOnlyDictionary<string, JsonElement>>();
    }

    internal static string RowId(UxObject obj, IReadOnlyDictionary<string, JsonElement> record)
    {
        var key = PocSpecModel.KeyField(obj);
        var raw = key == null ? string.Empty : PocSpecModel.Raw(record, key.Name);
        return raw.Length > 0 ? raw : "r" + StableHash(string.Join("|", record.Values.Select(v => v.GetRawText())));
    }

    // string.GetHashCode đổi theo từng tiến trình .NET — id dòng phải giữ nguyên giữa hai lần dựng (neo ghi chú,
    // script, UAT) nên dùng FNV-1a 32 bit.
    internal static string StableHash(string text)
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
    internal string DataIsland()
    {
        var objects = new Dictionary<string, object>();
        foreach (var obj in Model.Blueprint.Objects)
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
                label = key == null && PocSpecModel.CaptionFields(obj) is { Count: > 0 } caption ? caption.Select(FieldKey).ToList() : null,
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
                    reference = f.Type == UxFieldType.Reference && Model.Object(f.Reference) is { } target ? Entity(target) : null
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

    internal string RolesAttr(IReadOnlyList<string> audience)
    {
        if (Roles.Count < 2 || audience.Count == 0 || audience.Any(BaseRole.Is))
            return string.Empty;
        var roles = audience.Where(a => Roles.Contains(a, StringComparer.OrdinalIgnoreCase)).ToList();
        if (roles.Count == 0 || roles.Count >= Roles.Count)
            return string.Empty;
        return " data-roles=\"" + E(string.Join(",", roles)) + "\"";
    }

    // Cột trạng thái của engine CRUD chỉ biết Active / Inactive (ngừng dùng một giá trị danh mục, không xoá).
    internal static bool IsActiveInactive(UxField status) =>
        status.Options.Any(o => PocSpecModel.SameName(o, "Active")) && status.Options.Any(o => PocSpecModel.SameName(o, "Inactive"));

    internal static bool IsNumeric(UxField? field) => field?.Type is UxFieldType.Number or UxFieldType.Money;

    internal static string Icon(string? name, string fallback)
    {
        var s = (name ?? string.Empty).Trim().ToLowerInvariant();
        if (s.StartsWith("bi-", StringComparison.Ordinal)) s = s[3..];
        var clean = new string(s.Where(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-').ToArray()).Trim('-');
        return clean.Length == 0 ? fallback : clean;
    }

    internal static string JsString(string s) => s.Replace("\\", "\\\\").Replace("'", "\\'");

    internal static string E(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);
}
