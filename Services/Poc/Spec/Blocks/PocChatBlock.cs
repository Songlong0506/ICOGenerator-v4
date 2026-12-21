using System.Text;
using System.Text.Json;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using static ICOGenerator.Services.Poc.Spec.Blocks.PocRenderKit;
using static ICOGenerator.Services.Poc.Spec.PocSpecNames;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>
/// Khối <c>chat</c> — NHẮN TIN như Messenger: cột trái là danh sách hội thoại (ảnh đại diện, tên, tin cuối, giờ, chấm
/// chưa đọc, ô tìm), bên phải là luồng bong bóng của hội thoại đang mở (tin của tôi bên phải, màu chủ đạo; tin của người
/// kia bên trái kèm ảnh đại diện) và ô soạn tin "Aa" + nút gửi ở đáy. Gửi tin thì runtime thêm bản ghi tin nhắn vào
/// <c>pocStore</c> và đẩy hội thoại lên đầu danh sách.
///
/// <para>
/// Khối đứng trên đối tượng TIN NHẮN. Hội thoại là: trường khối khai ở <c>groupBy</c>, không thì trường tham chiếu
/// (không phải hệ thống) tới một đối tượng khác (Conversation, Chat Group…), không thì "người kia" — trường người khác
/// người gửi (Recipient): tin tôi gửi thuộc hội thoại với người nhận, tin người khác gửi thuộc hội thoại với người gửi.
/// "Tôi" là người gửi xuất hiện nhiều nhất trong dữ liệu mẫu (<see cref="PocSocial.Me"/>).
/// </para>
/// <para>
/// Ca gốc: E2E "Bosch Connect" — người dùng chốt Messenger (nhắn 1–1, nhắn bất kỳ ai, chat nhóm, gửi ảnh) mà ứng dụng
/// không có dạng màn nào vẽ được một luồng tin nhắn; prompt POC từng chỉ sang khối <c>widget</c> tự viết.
/// </para>
/// </summary>
internal sealed class PocChatBlock : PocObjectBlockModule
{
    private static readonly System.Text.RegularExpressions.Regex PhotoWords = new(@"(photo|image|picture|attach|file|ảnh|hình|tệp)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public override PocBlockInfo Info { get; } = new(PocBlockType.Chat, "Messenger")
    {
        ObjectBound = true,
        Component = "chat",
        Patterns = new[] { UxPattern.Chat },
        Assets = new[] { "styles/kit-social.css", "scripts/kit-social.js" },
        Prompt = "`object` (TIN NHẮN), tuỳ chọn `field` (nội dung tin; mặc định đoạn văn đầu tiên), `groupBy` (trường gom thành hội thoại — tham chiếu tới Conversation/Group Chat, hoặc trường người nhận): NHẮN TIN kiểu Messenger — danh sách hội thoại bên trái (tên, tin cuối, giờ, chấm chưa đọc, ô tìm), luồng bong bóng bên phải (tin của tôi bên phải), ô soạn tin + nút gửi (nút tạo tin của màn); hành động trên một tin (thu hồi, báo cáo) vào menu \"…\" của bong bóng. Dữ liệu mẫu: vài hội thoại, mỗi hội thoại 3–6 tin xen kẽ hai phía, đủ người gửi + giờ gửi."
    };

    protected override string RenderObject(PocRenderKit kit, PocBlock block, UxObject obj, PocScreenContext ctx, string id)
    {
        var text = PocSocial.Content(obj, block.Field);
        var sender = PocSocial.Author(obj);
        var sent = PocGalleryBlock.PostedAt(obj);
        var media = PocSocial.Media(obj);
        var group = Group(obj, block, sender);
        var records = kit.Records(obj);
        var me = PocSocial.Me(records, sender);

        var rowActions = ctx.Take(UxPlacement.Row);
        var headActions = ctx.Take(UxPlacement.DetailHeader);
        var filters = ctx.Take(UxPlacement.Filter);
        // Mọi nút TẠO TIN của màn thuộc ô soạn tin: nút gửi ảnh/tệp ("Send Photo") là nút ảnh của ô soạn, nút còn lại là
        // nút gửi — không nút nào đứng ở đầu màn (ca E2E "Bosch Connect" v2: "Send Photo" nằm cạnh tiêu đề Messenger).
        var creates = ctx.Pending.Where(a => a.Placement == UxPlacement.Toolbar && kit.Model.Task(a.Task) is { Kind: UxTaskKind.Create } t
                                             && PocSpecModel.SameName(t.Object, obj.Name) && !kit.IsAutomatic(a)).ToList();
        ctx.Pending.RemoveAll(creates.Contains);
        var photo = creates.FirstOrDefault(a => PhotoWords.IsMatch(a.Label));
        var send = creates.FirstOrDefault(a => a != photo) ?? photo;
        var extraSends = creates.Where(a => a != send && a != photo).ToList();
        // Tạo hội thoại / nhóm chat (đối tượng mà tin nhắn trỏ tới) đứng trên danh sách hội thoại, như nút "New message".
        var target = group?.Type == UxFieldType.Reference ? kit.Model.Object(group.Reference) : null;
        var newThread = target == null ? new List<UxAction>() : ctx.Pending.Where(a => a.Placement == UxPlacement.Toolbar && kit.Model.Task(a.Task) is { Kind: UxTaskKind.Create } t
                                                   && PocSpecModel.SameName(t.Object, target.Name) && !kit.IsAutomatic(a)).ToList();
        ctx.Pending.RemoveAll(newThread.Contains);

        var threads = Threads(kit, records, group, sender, sent, me, target);
        var spec = new
        {
            text = text == null ? null : FieldKey(text),
            sender = sender == null ? null : FieldKey(sender),
            sent = sent == null ? null : FieldKey(sent),
            media = media == null ? null : FieldKey(media),
            group = group == null ? null : FieldKey(group),
            byPerson = group?.Type == UxFieldType.User,
            me
        };

        var sb = new StringBuilder("<div class=\"chat\" id=\"").Append(id).Append("\" data-poc-object=\"").Append(E(obj.Name))
            .Append("\" data-poc-entity=\"").Append(E(Entity(obj))).Append("\" data-chat=\"").Append(E(JsonSerializer.Serialize(spec))).Append("\">");
        foreach (var label in filters.Select(a => a.Label))
            sb.Append("<span class=\"visually-hidden\">").Append(E(label)).Append("</span>");

        // ---- danh sách hội thoại
        sb.Append("<aside class=\"chat-side\"><div class=\"chat-side-head\"><h3 class=\"chat-side-title\">Chats</h3>");
        foreach (var action in newThread)
            sb.Append(kit.Button(action, ctx, small: true, extraClass: null));
        sb.Append("</div><div class=\"search-box chat-search\"><i class=\"bi bi-search\" aria-hidden=\"true\"></i><input class=\"form-control\" type=\"search\" data-chat-search placeholder=\"Search chats\" aria-label=\"Search chats\"></div>");
        sb.Append("<ul class=\"chat-list\" role=\"list\">");
        for (var i = 0; i < threads.Count; i++)
        {
            var t = threads[i];
            var last = t.Messages[^1];
            var fromMe = me.Length > 0 && sender != null && PocSpecModel.SameName(PocSpecModel.Raw(last, sender.Name), me);
            var preview = (fromMe ? "You: " : string.Empty) + Preview(text, media, last);
            sb.Append("<li><button type=\"button\" class=\"chat-item").Append(i == 0 ? " is-on" : string.Empty).Append(!fromMe && i > 0 ? " is-unread" : string.Empty)
              .Append("\" data-thread=\"").Append(E(t.Key)).Append('"').Append(i == 0 ? " aria-current=\"true\"" : string.Empty).Append(" data-no-toast>")
              .Append("<span class=\"avatar chat-avatar gal-tone-").Append(PocGalleryBlock.Tone(t.Title)).Append("\" aria-hidden=\"true\">").Append(E(Initials(t.Title))).Append("</span>")
              .Append("<span class=\"chat-item-main\"><span class=\"chat-name\">").Append(E(t.Title)).Append("</span><span class=\"chat-last\">").Append(E(preview)).Append("</span></span>")
              .Append("<span class=\"chat-time\">").Append(E(Short(sent, last))).Append("</span><span class=\"chat-dot\" aria-hidden=\"true\"></span></button></li>");
        }
        sb.Append("</ul></aside>");

        // ---- luồng tin nhắn
        sb.Append("<section class=\"chat-pane\" aria-label=\"Conversation\">");
        if (threads.Count == 0)
            sb.Append(EmptyState("No conversations yet", "Start a conversation and your messages appear here."));
        for (var i = 0; i < threads.Count; i++)
        {
            var t = threads[i];
            sb.Append("<div class=\"chat-thread\" data-thread=\"").Append(E(t.Key)).Append('"').Append(i == 0 ? string.Empty : " hidden").Append('>');
            sb.Append("<header class=\"chat-head\"><button type=\"button\" class=\"chat-back\" data-chat-back aria-label=\"Back to chats\" data-no-toast><i class=\"bi bi-arrow-left\" aria-hidden=\"true\"></i></button><span class=\"avatar chat-avatar gal-tone-").Append(PocGalleryBlock.Tone(t.Title)).Append("\" aria-hidden=\"true\">")
              .Append(E(Initials(t.Title))).Append("</span><div class=\"chat-head-main\"><div class=\"chat-name\">").Append(E(t.Title)).Append("</div><div class=\"chat-head-sub\">")
              .Append(t.People.Count > 2 ? t.People.Count + " members" : "Active now").Append("</div></div>");
            if (headActions.Count > 0)
                sb.Append("<div class=\"chat-head-actions\" data-id=\"").Append(E(RowId(obj, t.Messages[^1]))).Append("\">").Append(kit.ActionBar(CompactRow(headActions), ctx, small: true)).Append("</div>");
            sb.Append("</header><div class=\"chat-msgs\" role=\"log\" aria-live=\"polite\">");
            string? previous = null;
            foreach (var message in t.Messages)
            {
                var who = sender == null ? string.Empty : PocSpecModel.Raw(message, sender.Name);
                var mine = me.Length > 0 && PocSpecModel.SameName(who, me);
                var day = sent == null ? string.Empty : PocSpecModel.Raw(message, sent.Name) is { Length: >= 10 } d ? d[..10] : string.Empty;
                if (day.Length > 0 && day != previous)
                    sb.Append("<div class=\"chat-day\" data-day=\"").Append(E(day)).Append("\">").Append(E(day)).Append("</div>");
                previous = day.Length > 0 ? day : previous;
                sb.Append(Bubble(kit, ctx, obj, message, text, media, sent, who, mine, t.People.Count > 2, rowActions));
            }
            sb.Append("</div></div>");
        }
        sb.Append("<form class=\"chat-composer\" data-chat-form><button type=\"button\" class=\"chat-tool\" data-chat-photo");
        if (photo != null && photo != send)
            sb.Append(" data-poc-action=\"").Append(E(photo.Task)).Append("\" data-poc-kind=\"create\"");
        var photoLabel = photo != null && photo != send ? photo.Label : "Add a photo";
        sb.Append(" title=\"").Append(E(photoLabel)).Append("\" data-no-toast><i class=\"bi bi-image\" aria-hidden=\"true\"></i><span class=\"visually-hidden\">")
          .Append(E(photoLabel)).Append("</span></button>")
          .Append("<input class=\"form-control\" type=\"text\" name=\"message\" placeholder=\"Aa\" aria-label=\"Type a message\" autocomplete=\"off\">");
        sb.Append("<button type=\"submit\" class=\"chat-send\" data-chat-send");
        if (send != null)
            sb.Append(" data-poc-action=\"").Append(E(send.Task)).Append("\" data-poc-kind=\"create\" title=\"").Append(E(send.Label)).Append('"');
        sb.Append(" data-no-toast><i class=\"bi bi-send-fill\" aria-hidden=\"true\"></i><span class=\"visually-hidden\">").Append(E(send?.Label ?? "Send"));
        foreach (var extra in extraSends)
            sb.Append(" (").Append(E(extra.Label)).Append(')');
        sb.Append("</span></button></form>");
        sb.Append("</section>");
        if (rowActions.Count > 0)
            sb.Append("<template data-poc-row-actions>").Append(kit.ActionBar(CompactRow(rowActions), ctx, small: true)).Append("</template>");
        sb.Append("</div>\n");
        if (rowActions.Count > 0 && records.Count == 0)
            sb.Append("<div hidden>").Append(kit.ActionBar(rowActions, ctx, small: true)).Append("</div>");
        kit.Hooks.Add($"'{ctx.Screen.Name}': chat #{id} (conversations button.chat-item[data-thread]; messages .chat-msg[data-id] in .chat-thread[data-thread]; the composer form[data-chat-form])");
        return sb.ToString();
    }

    /// <summary>Trường gom tin thành hội thoại: <c>groupBy</c>, rồi tham chiếu tới đối tượng khác, rồi người nhận.</summary>
    internal static UxField? Group(UxObject obj, PocBlock block, UxField? sender) =>
        (string.IsNullOrWhiteSpace(block.GroupBy) ? null : PocSpecModel.Field(obj, block.GroupBy))
        ?? obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.Reference && !f.System && !PocSpecModel.SameName(f.Reference, obj.Name))
        ?? obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.User && f != sender);

    internal sealed record ChatThread(string Key, string Title, List<IReadOnlyDictionary<string, JsonElement>> Messages, List<string> People);

    /// <summary>Các hội thoại, hội thoại có tin mới nhất trước; tin trong một hội thoại theo giờ gửi tăng dần.</summary>
    internal static List<ChatThread> Threads(PocRenderKit kit, IReadOnlyList<IReadOnlyDictionary<string, JsonElement>> records,
        UxField? group, UxField? sender, UxField? sent, string me, UxObject? target)
    {
        string KeyOf(IReadOnlyDictionary<string, JsonElement> r)
        {
            if (group == null)
                return "all";
            var value = PocSpecModel.Raw(r, group.Name);
            if (group.Type == UxFieldType.User && sender != null && me.Length > 0 && !PocSpecModel.SameName(PocSpecModel.Raw(r, sender.Name), me))
                return PocSpecModel.Raw(r, sender.Name); // tin người kia gửi tôi: hội thoại là với người gửi
            return value.Length > 0 ? value : "—";
        }
        string TitleOf(string key, List<string> people)
        {
            if (group == null)
                return "Conversation";
            if (target != null && kit.ReferenceTitle(group, key) is { } title)
                return WithoutMe(title);
            if (target != null && kit.ReferencedId(target, key) is { } rid && kit.Records(target).FirstOrDefault(x => RowId(target, x) == rid) is { } rec)
            {
                var label = Label(target, rec);
                if (!PocSpecModel.SameName(label, key) && !PocSpecModel.SameName(label, rid))
                    return WithoutMe(label);
                // Hội thoại 1–1 không đặt tên: tiêu đề chỉ còn là mã ("CONV-0001") ⇒ người tham gia trừ tôi, như Messenger
                // (ca E2E "Bosch Connect" v4). Trường người của hội thoại (Participants…) trước, không thì người đã nhắn.
                var members = target.Fields.Where(f => f.Type == UxFieldType.User && !f.System)
                    .Select(f => PocSpecModel.Raw(rec, f.Name)).FirstOrDefault(v => v.Length > 0);
                if (members != null)
                    return WithoutMe(members);
            }
            var others = people.Where(p => !PocSpecModel.SameName(p, me)).ToList();
            return others.Count > 0 && (target != null || group.Type == UxFieldType.User) ? string.Join(", ", others) : key;
        }
        // Tên hội thoại là danh sách người tham gia ("Bui Thanh Son, Le Thi Thu Ha") ⇒ bỏ "tôi", như Messenger chỉ hiện người kia.
        string WithoutMe(string title)
        {
            var people = title.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (me.Length == 0 || people.Length < 2 || !people.Any(p => PocSpecModel.SameName(p, me)))
                return title;
            return string.Join(", ", people.Where(p => !PocSpecModel.SameName(p, me)));
        }
        string At(IReadOnlyDictionary<string, JsonElement> r) => sent == null ? string.Empty : PocSpecModel.Raw(r, sent.Name);

        return records.Select((r, i) => (Record: r, Index: i))
            .GroupBy(p => KeyOf(p.Record), StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var messages = g.OrderBy(p => At(p.Record), StringComparer.Ordinal).ThenBy(p => p.Index).Select(p => p.Record).ToList();
                var people = sender == null ? new List<string>()
                    : messages.Select(m => PocSpecModel.Raw(m, sender.Name)).Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (me.Length > 0 && !people.Contains(me, StringComparer.OrdinalIgnoreCase))
                    people.Add(me);
                return new ChatThread(g.Key, TitleOf(g.Key, people), messages, people);
            })
            .OrderByDescending(t => At(t.Messages[^1]), StringComparer.Ordinal)
            .ToList();
    }

    private static string Preview(UxField? text, UxField? media, IReadOnlyDictionary<string, JsonElement> message)
    {
        var body = text == null ? string.Empty : PocSpecModel.Raw(message, text.Name);
        if (body.Length == 0 && media != null && PocSpecModel.Raw(message, media.Name).Length > 0)
            return "Sent a photo";
        return body.Length > 60 ? body[..57].TrimEnd() + "…" : body;
    }

    /// <summary>Giờ ngắn trên danh sách hội thoại: <c>HH:mm</c> của giờ gửi (runtime đổi sang "2 h", "Mon").</summary>
    private static string Short(UxField? sent, IReadOnlyDictionary<string, JsonElement> message)
    {
        var raw = sent == null ? string.Empty : PocSpecModel.Raw(message, sent.Name);
        return raw.Length >= 16 ? raw.Substring(11, 5) : PocSpecModel.Display(sent, raw);
    }

    private static string Bubble(PocRenderKit kit, PocScreenContext ctx, UxObject obj, IReadOnlyDictionary<string, JsonElement> message, UxField? text,
        UxField? media, UxField? sent, string who, bool mine, bool showName, List<UxAction> rowActions)
    {
        var sb = new StringBuilder("<div class=\"chat-msg ").Append(mine ? "is-me" : "is-them").Append("\" data-id=\"").Append(E(RowId(obj, message))).Append("\">");
        if (!mine)
            sb.Append("<span class=\"avatar chat-avatar-sm gal-tone-").Append(PocGalleryBlock.Tone(who)).Append("\" title=\"").Append(E(who)).Append("\" aria-hidden=\"true\">").Append(E(Initials(who.Length > 0 ? who : "?"))).Append("</span>");
        sb.Append("<div class=\"chat-msg-main\">");
        if (!mine && showName && who.Length > 0)
            sb.Append("<div class=\"chat-from\">").Append(E(who)).Append("</div>");
        var body = text == null ? string.Empty : PocSpecModel.Raw(message, text.Name);
        if (media != null && PocSpecModel.Raw(message, media.Name) is { Length: > 0 } file)
            sb.Append("<div class=\"chat-photo gal-tone-").Append(PocGalleryBlock.Tone(file)).Append("\" title=\"").Append(E(file)).Append("\"><i class=\"bi bi-image\" aria-hidden=\"true\"></i></div>");
        if (body.Length > 0)
            sb.Append("<div class=\"chat-bubble\">").Append(E(body)).Append("</div>");
        var at = sent == null ? string.Empty : PocSpecModel.Raw(message, sent.Name);
        if (at.Length > 0)
            sb.Append("<time class=\"chat-at\" datetime=\"").Append(E(at)).Append("\">").Append(E(PocSpecModel.Display(sent, at))).Append("</time>");
        sb.Append("</div>");
        if (rowActions.Count > 0)
            sb.Append("<div class=\"chat-msg-actions\">").Append(kit.ActionBar(CompactRow(rowActions), ctx, small: true)).Append("</div>");
        return sb.Append("</div>").ToString();
    }

    public override PocBlockShape Shape(PocRenderKit kit, PocBlock block, UxObject? target) =>
        target == null || Group(target, block, PocSocial.Author(target)) is not { } g ? PocBlockShape.None : PocBlockShape.OfFields(new List<string> { g.Name });

    public override void WriteHandoff(StringBuilder sb, PocRenderedBlock block, UxObject? target)
    {
        if (target == null)
            return;
        var group = Group(target, block.Source, PocSocial.Author(target));
        sb.AppendLine("  - Messenger layout: conversations on the left (avatar, name, last message — \"You: …\" when it is mine —, time, unread dot, a search box), the open conversation on the right.");
        sb.AppendLine("  - Conversations are grouped by " + (group == null ? "nothing (one thread)" : group.Name)
                      + "; the newest conversation first; messages oldest → newest with a day separator.");
        sb.AppendLine("  - My messages are primary-coloured bubbles on the right; the other side's are grey bubbles on the left with their avatar (and name in a group chat).");
        sb.AppendLine("  - The composer at the bottom (photo button, \"Aa\" input, send) posts on Enter and moves the conversation to the top; message actions (unsend, report…) sit in a \"…\" menu on the bubble.");
        sb.AppendLine("  - On a phone the list and the conversation are two screens: tapping a conversation opens it, a back arrow returns.");
    }
}
