using System.Text;
using System.Text.Json;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Requirements.Ux;
using static ICOGenerator.Services.Poc.Spec.Blocks.PocRenderKit;
using static ICOGenerator.Services.Poc.Spec.PocSpecNames;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>
/// Khối <c>gallery</c> — lưới THẺ để người dùng phổ thông DUYỆT rồi CHỌN / MUA / ĐẶT (chợ, cửa hàng, đặt chỗ): mỗi
/// bản ghi một thẻ với ảnh bìa (ô giữ chỗ tô màu theo nhóm khi bản demo không có ảnh thật), tiêu đề, trạng thái, MỘT
/// con số nổi bật (giá…; 0 hiện "Free"), 1–2 thông tin phụ và hành động trên dòng; trên lưới là ô tìm và chip lọc
/// nhanh theo một nhóm. Khác <c>library</c> (chỗ chỉ đọc tài liệu) ở chỗ chở hành động — đây là màn NHÀ dạng thẻ.
/// Runtime (<c>runtime.js</c>) giữ thẻ theo <c>pocStore</c>: thêm, sửa, chuyển trạng thái, xoá đều hiện ngay trên lưới.
///
/// <para>
/// Ba quyết định cho thẻ giống một trang bán hàng chứ không phải một dòng bảng xếp dọc:
/// </para>
/// <list type="bullet">
///   <item><b>Một nút trên thẻ</b> — hành động <c>primary</c> (không có thì hành động đầu tiên); phần còn lại vào
///   menu "…", hành động sửa/xoá chính bản ghi đứng dưới nhãn "Owner only" (bản demo không biết ai là chủ tin).</item>
///   <item><b>Chỉ hiện bản ghi đang "bán"</b> — trạng thái mà nút chính chờ (<c>when</c> của hành động primary); bản
///   ghi ở trạng thái khác ẩn sau công tắc "Show all statuses". Nút chính không gắn trạng thái ⇒ không lọc.</item>
///   <item><b>Bấm thẻ mở trang sản phẩm</b> (runtime) — ảnh lớn, giá, mô tả, mọi hành động của thẻ cộng các hành
///   động <c>detail-header</c> của màn (khối này nhận chúng; trước đây chúng rơi lên thanh đầu màn).</item>
/// </list>
///
/// Ca gốc: chợ đồ cũ nội bộ nhà máy — màn của người mua từng ra một <c>list-detail</c> mã tin đứng đầu, ảnh là tên
/// tệp trong một cột chữ và nút «Hold Item» bị cắt ở mép bảng; bản gallery đầu tiên thì mỗi thẻ năm nút xếp dọc,
/// tin Rejected/Removed hiện lẫn với tin đang bán và chip danh mục chỉ có "All".
/// </summary>
internal sealed class PocGalleryBlock : PocObjectBlockModule
{
    /// <summary>Số màu ảnh bìa (<c>.gal-tone-0</c>…) — runtime tính đúng công thức của <see cref="Tone"/>.</summary>
    internal const int Tones = 6;

    public override PocBlockInfo Info { get; } = new(PocBlockType.Gallery, "Card gallery")
    {
        ObjectBound = true,
        Component = "gallery",
        Patterns = new[] { UxPattern.Gallery },
        Assets = new[] { "styles/kit-gallery.css" },
        Prompt = "`object`, tuỳ chọn `field` (con số nổi bật trên thẻ — giá; mặc định trường tiền đầu tiên), `columns` (1–2 thông tin phụ trên thẻ), `filters` (MỘT trường làm chip lọc nhanh — danh mục, tình trạng): lưới THẺ để người dùng DUYỆT rồi CHỌN/MUA/ĐẶT — ảnh bìa, tiêu đề, trạng thái, giá, MỘT nút chính trên thẻ (phần còn lại vào menu \"…\"), bấm thẻ mở trang sản phẩm chở cả hành động detail-header của màn; chỉ hiện bản ghi ở trạng thái mà nút chính chờ."
    };

    /// <summary>Trường làm con số nổi bật: <c>field</c> khai báo, không thì trường tiền đầu tiên, rồi trường số.</summary>
    internal static UxField? Highlight(PocBlock block, UxObject obj) =>
        // Chỉ tiền/số làm con số nổi bật — ca E2E "Bosch Connect" v5: agent khai `field` là ngày gửi lời mời, thẻ người in
        // đậm "2026-12-19 15:00" màu chủ đạo ở chỗ của giá.
        (block.Field.Trim().Length > 0 && PocSpecModel.Field(obj, block.Field) is { Type: UxFieldType.Money or UxFieldType.Number } declared ? declared : null)
        ?? obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.Money)
        ?? obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.Number);

    /// <summary>
    /// Trường người làm tiêu đề thẻ khi đối tượng không có tên riêng (không có trường chữ, hoặc tiêu đề chỉ là mã hệ thống):
    /// người tạo (người gửi lời mời), không thì trường người đầu tiên. <c>null</c> ⇒ thẻ thường.
    /// </summary>
    internal static UxField? PersonTitle(UxObject obj, UxField? title, UxField? key) =>
        title != null && !(title == key && key.System) ? null
            : obj.Fields.FirstOrDefault(IsCreator) ?? obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.User);

    /// <summary>Màu ảnh bìa của một nhóm — tổng mã ký tự, chia lấy dư; <c>runtime.js</c> (<c>rtGalleryTone</c>) tính y hệt.</summary>
    internal static int Tone(string? group) => (group ?? string.Empty).Sum(c => (int)c) % Tones;

    /// <summary>Trạng thái "đang bán": trạng thái mà hành động primary trên thẻ chờ. Rỗng ⇒ hiện mọi bản ghi.</summary>
    internal static List<string> LiveStates(IEnumerable<UxAction> rowActions) =>
        rowActions.Where(a => a.Prominence == UxProminence.Primary && !string.IsNullOrWhiteSpace(a.WhenState))
            .Select(a => a.WhenState.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Nút nằm thẳng trên thẻ: các hành động primary; không có thì hành động đầu tiên không ở menu "…".</summary>
    internal static List<UxAction> CardMain(IReadOnlyList<UxAction> rowActions)
    {
        var primary = rowActions.Where(a => a.Prominence == UxProminence.Primary).ToList();
        if (primary.Count > 0)
            return primary;
        return rowActions.Where(a => a.Prominence != UxProminence.Overflow).Take(1).ToList();
    }

    /// <summary>
    /// Con số nổi bật như thẻ hiện: tiền bằng 0 là "Free" (đồ cho tặng), còn lại định dạng như ô bảng. <paramref name="free"/>
    /// = cờ "cho tặng" của bản ghi đang bật (xem <see cref="FreeFlag"/>) — đồ tặng thường để TRỐNG giá, thẻ không được câm.
    /// </summary>
    internal static string PriceText(UxField price, string raw, bool free = false) =>
        free || price.Type == UxFieldType.Money && PocSpecModel.Number(raw) == 0m ? "Free" : PocSpecModel.Display(price, raw);

    /// <summary>
    /// Trường bool "cho tặng / miễn phí" của đối tượng (Is Free, Free Item, Cho tặng…). Ca gốc: chợ nội bộ, tin cho tặng
    /// có Is Free = true và Price = null — thẻ hiện không giá, trong khi chợ thật in đậm "Free" như một mức giá.
    /// </summary>
    internal static UxField? FreeFlag(UxObject obj) =>
        obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.Bool
            && (f.Name.Contains("free", StringComparison.OrdinalIgnoreCase) || f.Name.Contains("tặng", StringComparison.OrdinalIgnoreCase) || f.Name.Contains("miễn phí", StringComparison.OrdinalIgnoreCase)));

    /// <summary>Trường thời điểm đăng — nền của lựa chọn "Newest": datetime/date có tên created/posted, không thì datetime đầu tiên.</summary>
    internal static UxField? PostedAt(UxObject obj) =>
        obj.Fields.FirstOrDefault(f => f.Type is UxFieldType.DateTime or UxFieldType.Date
            && (f.Name.Contains("created", StringComparison.OrdinalIgnoreCase) || f.Name.Contains("posted", StringComparison.OrdinalIgnoreCase)))
        ?? obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.DateTime);

    private static bool IsOn(string raw) => raw is "true" or "True" or "1" or "yes" or "Yes";

    /// <summary>
    /// Hành động chỉ CHỦ bản ghi làm: sửa/xoá chính đối tượng của khối, hoặc đổi trạng thái mà CHỈ vai tạo ra bản ghi
    /// làm (actor của task <c>create</c> — người bán gia hạn tin, sửa rồi gửi duyệt lại…). Trên thẻ chúng đứng dưới
    /// "Owner only" của menu "…"; trên trang sản phẩm chúng tách khỏi nút của người mua (runtime đọc <c>.gal-owner</c>).
    /// Ca gốc: "Edit Listing" là task <c>transition</c> (Active → Pending Review) của Seller — xét theo kind thì nó đứng
    /// lẫn với nút của người mua, còn "Edit Price" (kind <c>edit</c>) mới vào "Owner only".
    /// </summary>
    private static List<UxAction> OwnerActions(PocRenderKit kit, UxObject obj, IEnumerable<UxAction> actions)
    {
        bool Mine(UxTask t) => t.Object.Length == 0 || PocSpecModel.SameName(t.Object, obj.Name);
        var creators = kit.Model.Blueprint.Tasks.Where(t => t.Kind == UxTaskKind.Create && Mine(t))
            .SelectMany(t => t.Actors).Where(a => a.Trim().Length > 0 && !UxRoles.IsSystem(a)).ToList();
        bool ByCreator(UxTask t) => creators.Count > 0 && t.Actors.Count > 0
            && t.Actors.All(a => creators.Any(c => PocSpecModel.SameName(c, a)));
        return actions.Where(a => a.Prominence != UxProminence.Primary && kit.Model.Task(a.Task) is { } t && Mine(t)
                                  && (t.Kind is UxTaskKind.Edit or UxTaskKind.Delete || t.Kind == UxTaskKind.Transition && ByCreator(t))).ToList();
    }

    protected override string RenderObject(PocRenderKit kit, PocBlock block, UxObject obj, PocScreenContext ctx, string id)
    {
        var filters = ctx.Take(UxPlacement.Filter);
        var rowActions = ctx.Take(UxPlacement.Row);
        var detailActions = ctx.Take(UxPlacement.DetailHeader);
        var search = SearchPlaceholder(filters, obj);
        var key = PocSpecModel.KeyField(obj);
        var title = PocSpecModel.TitleField(obj) ?? key;
        // Thẻ NGƯỜI: đối tượng không có tên riêng (lời mời kết bạn, yêu cầu tham gia) — tiêu đề là người gửi, ảnh bìa là
        // ảnh đại diện lớn, như lưới "Friend requests" của Facebook (ca E2E "Bosch Connect" v2: bảng Receiver / Created By).
        var person = PersonTitle(obj, title, key);
        if (person != null)
            title = person;
        var status = PocSpecModel.StatusField(obj);
        var cover = obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.File);
        var price = Highlight(block, obj);
        var free = price == null ? null : FreeFlag(obj);
        var posted = PostedAt(obj);
        var facet = (block.Filters.Count > 0 ? block.Filters : obj.Fields.Where(f => f.Type is UxFieldType.Enum or UxFieldType.Reference && f != status).Select(f => f.Name))
            .Select(n => PocSpecModel.Field(obj, n)).FirstOrDefault(f => f != null && f != status);
        var meta = CardFields(obj, block.Columns, new[] { cover, price, facet });
        var records = kit.Records(obj);
        var live = status == null ? new List<string>() : LiveStates(rowActions);
        bool IsLive(string state) => live.Count == 0 || live.Any(s => PocSpecModel.SameName(s, state));
        string StateOf(IReadOnlyDictionary<string, JsonElement> r) => status == null ? string.Empty : PocSpecModel.Raw(r, status.Name);
        var shown = records.Count(r => IsLive(StateOf(r)));

        var spec = new
        {
            title = title == null ? null : FieldKey(title),
            key = key == null ? null : FieldKey(key),
            status = status == null ? null : FieldKey(status),
            price = price == null ? null : FieldKey(price),
            free = free == null ? null : FieldKey(free),
            posted = posted == null ? null : FieldKey(posted),
            facet = facet == null ? null : FieldKey(facet),
            meta = meta.Select(n => FieldKey(PocSpecModel.Field(obj, n)!)).ToList(),
            live,
            person = person != null
        };
        var sb = new StringBuilder("<div class=\"gallery\" id=\"").Append(id).Append("\" data-poc-object=\"").Append(E(obj.Name))
            .Append("\" data-poc-entity=\"").Append(E(Entity(obj))).Append("\" data-gallery=\"").Append(E(JsonSerializer.Serialize(spec))).Append("\">");

        sb.Append("<div class=\"gal-bar\"><div class=\"search-box\"><i class=\"bi bi-search\" aria-hidden=\"true\"></i><input class=\"form-control\" type=\"search\" data-gal-search placeholder=\"")
          .Append(E(search)).Append("\" aria-label=\"").Append(E(search)).Append("\"></div><span class=\"gal-count\">")
          .Append(shown).Append(' ').Append(E(Plural(obj.Name))).Append("</span>");
        // Sắp xếp như mọi trang bán hàng: thứ tự gốc, mới nhất (khi có ngày đăng), giá tăng/giảm (khi có giá).
        if (price != null || posted != null)
        {
            sb.Append("<select class=\"form-select form-select-sm gal-sort\" data-gal-sort data-no-toast aria-label=\"Sort by\"><option value=\"\">Sort: Recommended</option>");
            if (posted != null)
                sb.Append("<option value=\"newest\">Newest first</option>");
            if (price != null)
                sb.Append("<option value=\"price-asc\">Price: low to high</option><option value=\"price-desc\">Price: high to low</option>");
            sb.Append("</select>");
        }
        if (shown < records.Count)
            sb.Append("<label class=\"gal-all form-check form-switch\"><input class=\"form-check-input\" type=\"checkbox\" role=\"switch\" data-gal-all data-no-toast> Show all statuses</label>");
        sb.Append("</div>");
        sb.Append(HiddenLabels(filters, search));
        if (facet != null)
        {
            var options = FacetOptions(facet, records);
            if (options.Count > 1)
            {
                sb.Append("<div class=\"gal-chips\" role=\"group\" aria-label=\"Filter by ").Append(E(facet.Name)).Append("\">")
                  .Append("<button type=\"button\" class=\"gal-chip is-on\" data-gal-facet=\"\" aria-pressed=\"true\" data-no-toast>All</button>");
                foreach (var option in options)
                    sb.Append("<button type=\"button\" class=\"gal-chip\" data-gal-facet=\"").Append(E(option)).Append("\" aria-pressed=\"false\" data-no-toast>")
                      .Append(E(option)).Append("</button>");
                sb.Append("</div>");
            }
        }

        sb.Append("<div class=\"gal-grid\" id=\"").Append(id).Append("-grid\" role=\"list\">");
        if (records.Count == 0)
            sb.Append(EmptyState("No " + Plural(obj.Name).ToLowerInvariant() + " yet", "Items appear here as soon as they are posted."));
        var order = 0;
        foreach (var record in records)
        {
            var state = StateOf(record);
            var isFree = free != null && IsOn(PocSpecModel.Raw(record, free.Name));
            var name = title != null ? PocSpecModel.Raw(record, title.Name) : RowId(obj, record);
            var group = facet != null ? PocSpecModel.Raw(record, facet.Name) : string.Empty;
            sb.Append("<article class=\"gal-card\" role=\"listitem\" tabindex=\"0\" data-id=\"").Append(E(RowId(obj, record))).Append('"');
            if (state.Length > 0)
                sb.Append(" data-state=\"").Append(E(state)).Append('"');
            if (facet != null)
                sb.Append(" data-facet=\"").Append(E(group)).Append('"');
            sb.Append(" data-order=\"").Append(order++).Append('"');
            if (price != null)
                sb.Append(" data-price=\"").Append(E(isFree ? "0" : PocSpecModel.Raw(record, price.Name))).Append('"');
            if (posted != null)
                sb.Append(" data-posted=\"").Append(E(PocSpecModel.Raw(record, posted.Name))).Append('"');
            sb.Append(" aria-label=\"").Append(E(name)).Append('"');
            if (!IsLive(state))
                sb.Append(" hidden");
            sb.Append('>');
            if (person != null)
                sb.Append("<div class=\"gal-cover gal-person-cover gal-tone-").Append(Tone(name)).Append("\" aria-hidden=\"true\"><span class=\"avatar gal-face\">")
                  .Append(E(Initials(name.Length > 0 ? name : "?"))).Append("</span></div>");
            else
                sb.Append("<div class=\"gal-cover gal-tone-").Append(Tone(group)).Append("\" aria-hidden=\"true\"><i class=\"bi bi-image\"></i><span class=\"gal-cover-label\">")
                  .Append(E(group)).Append("</span></div>");
            sb.Append("<div class=\"gal-body\"><div class=\"gal-top\"><h3 class=\"gal-title\">").Append(E(name)).Append("</h3>");
            if (state.Length > 0)
                sb.Append("<span class=\"gal-status\">").Append(Badge(state)).Append("</span>");
            sb.Append("</div>");
            if (price != null)
            {
                var text = PriceText(price, PocSpecModel.Raw(record, price.Name), isFree);
                sb.Append("<div class=\"gal-price").Append(text == "Free" ? " is-free" : string.Empty).Append("\">").Append(E(text)).Append("</div>");
            }
            var lines = meta.Select(n => PocSpecModel.Field(obj, n)!)
                .Select(f => (Field: f, Text: PocSpecModel.Display(f, PocSpecModel.Raw(record, f.Name))))
                .Where(l => l.Text.Length > 0).ToList();
            if (lines.Count > 0)
                sb.Append("<div class=\"gal-meta\">").Append(string.Concat(lines.Select(l => MetaSpan(l.Field.Type, l.Text)))).Append("</div>");
            sb.Append("</div>");
            if (rowActions.Count > 0)
                sb.Append("<div class=\"gal-actions\">").Append(CardBar(kit, ctx, obj, rowActions, state)).Append("</div>");
            sb.Append("</article>");
        }
        sb.Append("</div>");
        if (rowActions.Count > 0)
            sb.Append("<template data-poc-row-actions>").Append(CardBar(kit, ctx, obj, rowActions, null)).Append("</template>");
        // Hành động của trang sản phẩm: runtime chép khối này vào hộp thoại sản phẩm. Là một div ẩn (không phải
        // template) để nhãn vẫn nằm trong section — cổng nhãn hành động của PocAudit đọc chữ của section.
        // Hành động sửa/xoá của chủ tin bọc trong .gal-owner để trang sản phẩm tách chúng khỏi nút của người mua.
        if (detailActions.Count > 0)
        {
            var detailOwner = OwnerActions(kit, obj, detailActions);
            var buyer = detailActions.Except(detailOwner).ToList();
            sb.Append("<div class=\"gal-detail-actions\" hidden>");
            if (buyer.Count > 0)
                sb.Append(kit.ActionBar(buyer, ctx, small: false));
            if (detailOwner.Count > 0)
                sb.Append("<span class=\"gal-owner\">").Append(kit.ActionBar(detailOwner, ctx, small: false)).Append("</span>");
            sb.Append("</div>");
        }
        sb.Append("</div>\n");
        // Không có bản ghi nào thì nhãn hành động vẫn phải có trên màn (audit, đặc tả bàn giao, kịch bản UAT).
        if (rowActions.Count > 0 && records.Count == 0)
            sb.Append("<div hidden>").Append(kit.ActionBar(rowActions, ctx, small: true)).Append("</div>");
        kit.Hooks.Add($"'{ctx.Screen.Name}': gallery #{id} (cards .gal-card[data-id] in #{id}-grid; a card click opens the item dialog #pocItem)");
        return sb.ToString();
    }

    /// <summary>
    /// Giá trị của chip lọc nhanh: các lựa chọn của trường; trường tham chiếu không có danh sách lựa chọn nên lấy
    /// các giá trị có trong dữ liệu mẫu (theo thứ tự xuất hiện). Chỉ giữ giá trị có ít nhất một bản ghi.
    /// </summary>
    internal static List<string> FacetOptions(UxField facet, IReadOnlyList<IReadOnlyDictionary<string, JsonElement>> records)
    {
        var values = records.Select(r => PocSpecModel.Raw(r, facet.Name)).Where(v => v.Length > 0).ToList();
        var options = OptionsOf(facet);
        if (options.Count == 0)
            return values.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return options.Where(o => values.Any(v => PocSpecModel.SameName(v, o))).ToList();
    }

    private static string MetaSpan(string type, string text) =>
        type == UxFieldType.User
            ? "<span class=\"gal-person\"><i class=\"bi bi-person\" aria-hidden=\"true\"></i>" + E(text) + "</span>"
            : "<span>" + E(text) + "</span>";

    /// <summary>
    /// Nút của một thẻ: <see cref="CardMain"/> nằm thẳng trên thẻ, phần còn lại vào menu "…" — hành động sửa/xoá
    /// chính bản ghi đứng cuối dưới nhãn "Owner only". Menu không còn mục nào hiện ở trạng thái này thì ẩn luôn nút "…"
    /// (runtime giữ đúng điều đó khi trạng thái đổi — <c>rtGalleryMore</c>).
    /// </summary>
    private static string CardBar(PocRenderKit kit, PocScreenContext ctx, UxObject obj, List<UxAction> actions, string? state)
    {
        var main = CardMain(actions);
        var more = actions.Where(a => !main.Contains(a)).ToList();
        var owner = OwnerActions(kit, obj, more);
        bool Shows(UxAction a) => state == null || string.IsNullOrWhiteSpace(a.WhenState) || PocSpecModel.SameName(state, a.WhenState);

        var sb = new StringBuilder();
        foreach (var action in main)
            sb.Append(kit.Button(action, ctx, small: true, null, state));
        if (more.Count == 0)
            return sb.ToString();

        sb.Append("<div class=\"dropdown gal-more\"").Append(more.Any(Shows) ? string.Empty : " hidden")
          .Append("><button type=\"button\" class=\"btn btn-sm btn-outline-secondary\" data-bs-toggle=\"dropdown\" aria-expanded=\"false\" aria-label=\"More actions\" title=\"More actions\" data-no-toast><i class=\"bi bi-three-dots\"></i></button><ul class=\"dropdown-menu dropdown-menu-end\">");
        foreach (var action in more.Except(owner))
            sb.Append("<li>").Append(kit.Button(action, ctx, small: true, "dropdown-item", state)).Append("</li>");
        if (owner.Count > 0)
        {
            sb.Append("<li class=\"gal-owner-head\"").Append(owner.Any(Shows) ? string.Empty : " hidden").Append("><h6 class=\"dropdown-header\">Owner only</h6></li>");
            foreach (var action in owner)
                sb.Append("<li class=\"gal-owner\">").Append(kit.Button(action, ctx, small: true, "dropdown-item", state)).Append("</li>");
        }
        sb.Append("</ul></div>");
        return sb.ToString();
    }

    public override PocBlockShape Shape(PocRenderKit kit, PocBlock block, UxObject? target) =>
        target == null ? PocBlockShape.None : PocBlockShape.OfFields(block.Columns.Where(c => PocSpecModel.Field(target, c) != null).ToList());

    public override void WriteHandoff(StringBuilder sb, PocRenderedBlock block, UxObject? target)
    {
        if (target == null)
            return;
        var price = Highlight(block.Source, target);
        sb.Append("  - One card per record: cover image (placeholder tinted by group in the POC), title, status badge")
          .Append(price == null ? string.Empty : $", {price.Name} as the highlighted value (0 shows \"Free\")")
          .AppendLine(", 1–2 facts.");
        sb.AppendLine("  - One button on the card (the screen's primary row action, shown by status); the other row actions sit in a \"…\" menu, edit/delete of the record under \"Owner only\" — the real app shows those to the record's owner only.");
        sb.AppendLine("  - Only records in the state the primary action waits for are listed; a \"Show all statuses\" switch reveals the rest.");
        sb.AppendLine("  - Clicking a card opens the item page: large cover, price, description, a seller card (other items on offer), the buyer's actions first (primary one large), the owner's edit/delete under \"Owner only\", a report action as a quiet link — all by status — and every field under \"All details\".");
        sb.AppendLine("  - Search box, a \"Sort by\" (recommended / newest / price up / price down) and quick filter chips over the grid; two tiles per row on a phone, chips in one swipeable line.");
    }
}
