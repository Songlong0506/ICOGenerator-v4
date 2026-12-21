using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using static ICOGenerator.Services.Poc.Spec.Blocks.PocRenderKit;
using static ICOGenerator.Services.Poc.Spec.PocSpecNames;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>
/// Khối <c>notifications</c> — HỘP THÔNG BÁO của một người, như cái chuông của Facebook: tab "All / Unread", link "Mark
/// all as read", mỗi thông báo một dòng — biểu tượng (ảnh đại diện của người gây ra thông báo, không có thì chuông tô màu
/// theo loại), tiêu đề đậm + nội dung tối đa hai dòng, giờ tương đối (màu chủ đạo khi chưa đọc), chấm xanh chưa đọc, menu
/// "…" chở hành động của dòng. Bấm một dòng là đánh dấu đã đọc (runtime ghi cờ đã đọc vào <c>pocStore</c>).
///
/// <para>
/// Chỉ hiện thông báo CỦA TÔI: người nhận xuất hiện nhiều nhất trong dữ liệu mẫu (<see cref="PocSocial.Me"/>) — một hộp
/// thông báo không bao giờ là bảng thông báo của mọi người. Cột người nhận không có trên dòng.
/// </para>
/// <para>
/// Ca gốc: E2E "Bosch Connect" v4 — Notification List ra một bảng cột Recipient / Related Post / Is Read / Created At,
/// thông báo của ba người lẫn với nhau, mỗi dòng ba nút "Submit Appeal / Edit / Delete".
/// </para>
/// </summary>
internal sealed class PocNotificationsBlock : PocObjectBlockModule
{
    private static readonly Regex ReadWords = new(@"(\bread\b|\bseen\b|\bviewed\b|đã đọc|đã xem)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex RecipientWords = new(@"\b(recipient|receiver|to|user|người nhận)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public override PocBlockInfo Info { get; } = new(PocBlockType.Notifications, "Notification inbox")
    {
        ObjectBound = true,
        Component = "notifications",
        Patterns = new[] { UxPattern.Notifications },
        Assets = new[] { "styles/kit-social.css", "scripts/kit-social.js" },
        Prompt = "`object` (THÔNG BÁO), tuỳ chọn `field` (nội dung; mặc định đoạn văn đầu tiên): HỘP THÔNG BÁO kiểu cái chuông — tab All / Unread, \"Mark all as read\", mỗi thông báo một dòng: biểu tượng, tiêu đề đậm + nội dung, giờ tương đối, chấm chưa đọc; bấm là đã đọc; chỉ hiện thông báo của người nhận chính (không cột người nhận); hành động của dòng vào menu \"…\". Dữ liệu mẫu: 5–8 thông báo CỦA CÙNG MỘT người (vài cái chưa đọc), giờ khác nhau."
    };

    /// <summary>Cờ "đã đọc" (bool tên Is Read / Seen / Viewed…). Không có ⇒ mọi thông báo coi như chưa đọc.</summary>
    internal static UxField? ReadFlag(UxObject obj) => obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.Bool && ReadWords.IsMatch(f.Name));

    /// <summary>Người NHẬN thông báo: trường người tên Recipient / User…, không thì trường người đầu tiên không phải người tạo.</summary>
    internal static UxField? Recipient(UxObject obj) =>
        obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.User && RecipientWords.IsMatch(f.Name))
        ?? obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.User && !IsCreator(f));

    /// <summary>Người GÂY RA thông báo (ai thích / bình luận…): trường người khác người nhận. Không có ⇒ biểu tượng chuông.</summary>
    internal static UxField? Actor(UxObject obj, UxField? recipient) =>
        obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.User && f != recipient);

    protected override string RenderObject(PocRenderKit kit, PocBlock block, UxObject obj, PocScreenContext ctx, string id)
    {
        var read = ReadFlag(obj);
        var recipient = Recipient(obj);
        var actor = Actor(obj, recipient);
        var title = PocSpecModel.TitleField(obj);
        var text = PocSocial.Content(obj, block.Field);
        if (text == title)
            text = null;
        var when = PocGalleryBlock.PostedAt(obj);
        var kind = obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.Enum && f != PocSpecModel.StatusField(obj));
        var records = kit.Records(obj);
        var me = PocSocial.Me(records, recipient);
        var mine = PocSocial.Newest(records.Where(r => recipient == null || me.Length == 0 || PocSpecModel.SameName(PocSpecModel.Raw(r, recipient.Name), me)).ToList(), when, null);
        bool IsRead(IReadOnlyDictionary<string, JsonElement> r) => read != null && PocSocial.IsOn(PocSpecModel.Raw(r, read.Name));
        var unread = mine.Count(r => !IsRead(r));

        var rowActions = ctx.Take(UxPlacement.Row);
        rowActions.AddRange(ctx.Take(UxPlacement.DetailHeader));
        var filters = ctx.Take(UxPlacement.Filter);

        var spec = new
        {
            read = read == null ? null : FieldKey(read),
            recipient = recipient == null ? null : FieldKey(recipient),
            actor = actor == null ? null : FieldKey(actor),
            title = title == null ? null : FieldKey(title),
            text = text == null ? null : FieldKey(text),
            when = when == null ? null : FieldKey(when),
            me
        };
        var sb = new StringBuilder("<div class=\"notif\" id=\"").Append(id).Append("\" data-poc-object=\"").Append(E(obj.Name))
            .Append("\" data-poc-entity=\"").Append(E(Entity(obj))).Append("\" data-notifications=\"").Append(E(JsonSerializer.Serialize(spec))).Append("\">");
        foreach (var label in filters.Select(a => a.Label))
            sb.Append("<span class=\"visually-hidden\">").Append(E(label)).Append("</span>");
        sb.Append("<div class=\"notif-head\"><div class=\"notif-tabs\" role=\"tablist\">")
          .Append("<button type=\"button\" class=\"notif-tab is-on\" role=\"tab\" aria-selected=\"true\" data-notif-filter=\"all\" data-no-toast>All</button>")
          .Append("<button type=\"button\" class=\"notif-tab\" role=\"tab\" aria-selected=\"false\" data-notif-filter=\"unread\" data-no-toast>Unread <span class=\"notif-count\">").Append(unread).Append("</span></button></div>");
        if (read != null)
            sb.Append("<button type=\"button\" class=\"notif-link\" data-notif-all-read data-no-toast>Mark all as read</button>");
        sb.Append("</div><ul class=\"notif-list\" role=\"list\">");
        if (mine.Count == 0)
            sb.Append("<li>").Append(EmptyState("You're all caught up", "New notifications appear here.")).Append("</li>");
        foreach (var r in mine)
        {
            var isRead = IsRead(r);
            var who = actor == null ? string.Empty : PocSpecModel.Raw(r, actor.Name);
            var group = kind == null ? (title == null ? string.Empty : PocSpecModel.Raw(r, title.Name)) : PocSpecModel.Raw(r, kind.Name);
            sb.Append("<li class=\"notif-item").Append(isRead ? string.Empty : " is-unread").Append("\" data-id=\"").Append(E(RowId(obj, r))).Append("\" tabindex=\"0\">");
            sb.Append(who.Length > 0
                ? "<span class=\"avatar notif-icon gal-tone-" + PocGalleryBlock.Tone(who) + "\" aria-hidden=\"true\">" + E(Initials(who)) + "</span>"
                : "<span class=\"avatar notif-icon gal-tone-" + PocGalleryBlock.Tone(group) + "\" aria-hidden=\"true\"><i class=\"bi bi-bell-fill\"></i></span>");
            sb.Append("<div class=\"notif-main\">");
            var head = title == null ? string.Empty : PocSpecModel.Raw(r, title.Name);
            var body = text == null ? string.Empty : PocSpecModel.Raw(r, text.Name);
            if (head.Length > 0)
                sb.Append("<div class=\"notif-title\">").Append(E(head)).Append("</div>");
            if (body.Length > 0)
                sb.Append("<div class=\"notif-text\">").Append(E(body)).Append("</div>");
            if (head.Length == 0 && body.Length == 0)
                sb.Append("<div class=\"notif-title\">").Append(E(Label(obj, r))).Append("</div>");
            var at = when == null ? string.Empty : PocSpecModel.Raw(r, when.Name);
            if (at.Length > 0)
                sb.Append("<time class=\"feed-time notif-time\" datetime=\"").Append(E(at)).Append("\">").Append(E(PocSocial.When(when, r))).Append("</time>");
            sb.Append("</div>");
            if (rowActions.Count > 0)
                sb.Append("<div class=\"notif-actions\">").Append(kit.ActionBar(CompactRow(rowActions), ctx, small: true, PocSpecModel.StatusField(obj) is { } st ? PocSpecModel.Raw(r, st.Name) : null)).Append("</div>");
            sb.Append("<span class=\"notif-dot\" aria-label=\"").Append(isRead ? "Read" : "Unread").Append("\"></span></li>");
        }
        sb.Append("</ul>");
        if (rowActions.Count > 0)
            sb.Append("<template data-poc-row-actions>").Append(kit.ActionBar(CompactRow(rowActions), ctx, small: true)).Append("</template>");
        sb.Append("</div>\n");
        if (rowActions.Count > 0 && mine.Count == 0)
            sb.Append("<div hidden>").Append(kit.ActionBar(rowActions, ctx, small: true)).Append("</div>");
        kit.Hooks.Add($"'{ctx.Screen.Name}': notifications #{id} (rows li.notif-item[data-id]; tabs [data-notif-filter]; a click marks the row read)");
        return sb.ToString();
    }

    public override void WriteHandoff(StringBuilder sb, PocRenderedBlock block, UxObject? target)
    {
        if (target == null)
            return;
        sb.AppendLine("  - The signed-in user's notification inbox (the bell): only their notifications, newest first; no recipient column.");
        sb.AppendLine("  - Each row: the actor's avatar (or a bell tinted by type), bold title + text clamped to two lines, relative time (primary colour while unread), an unread dot; row actions in a \"…\" menu.");
        sb.AppendLine("  - Tabs All / Unread (with the unread count) and \"Mark all as read\"; clicking a row marks it read and opens what it is about.");
        sb.AppendLine("  - In the real app the same list drops down from the bell in the top bar, with the unread count as a red badge.");
    }
}
