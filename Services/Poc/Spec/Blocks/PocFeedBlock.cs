using System.Text;
using System.Text.Json;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using static ICOGenerator.Services.Poc.Spec.Blocks.PocRenderKit;
using static ICOGenerator.Services.Poc.Spec.PocSpecNames;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>
/// Khối <c>feed</c> — DÒNG BÀI ĐĂNG của một mạng xã hội: mỗi bản ghi là một thẻ bài (ảnh đại diện + tên người đăng,
/// nhóm, giờ đăng, biểu tượng "ai được xem", nội dung, ảnh, bài được chia sẻ lồng bên trong), dưới là dải đếm cảm xúc /
/// bình luận / chia sẻ, thanh ba nút Thích – Bình luận – Chia sẻ và luồng bình luận lồng hai cấp kèm ô "Write a
/// comment…". Trên dòng là dải story và ô soạn bài "What's on your mind?" (mở form tạo bài của thiết kế).
///
/// <para>
/// Ca gốc: E2E "Bosch Connect" (mạng xã hội nội bộ kiểu Facebook) — News Feed ra một BẢNG cột Content / Visibility /
/// Group / Shared Post / Status, mỗi dòng hai nút "Report Content" + "Add Comment", phân trang "Showing 1–10 of 13
/// posts"; bài đã bị gỡ (Removed) và đang ẩn tạm vẫn hiện cho nhân viên. Không có tên người đăng, không có giờ, không
/// thấy được một bình luận nào.
/// </para>
/// <list type="bullet">
///   <item><b>Hành động theo VAI trên thẻ</b> (<see cref="PocSocial.RoleOf"/>): Thích / Bình luận / Chia sẻ thành ba nút
///   của thanh dưới bài (Thích mở bảng sáu cảm xúc); mọi hành động khác của dòng và của đầu khung chi tiết (báo cáo,
///   sửa, xoá, ghim, ẩn) vào menu "…" ở góc thẻ — như mạng xã hội, không nút quản trị nào đứng trên bài.</item>
///   <item><b>Chỉ hiện bài đang "sống"</b>: trạng thái mà các nút của bài chờ (<c>when</c>); bài bị gỡ / ẩn tạm nằm sau
///   công tắc "Show hidden posts" cho vai kiểm duyệt. Không nút nào gắn trạng thái ⇒ hiện tất cả.</item>
///   <item><b>Bình luận là bản ghi thật</b> của đối tượng con trỏ về bài (<see cref="PocSocial.Comments"/>): dựng sẵn
///   hai bình luận mới nhất (phần còn lại sau "View N more comments"), trả lời lồng dưới bình luận cha; gõ bình luận
///   thì runtime thêm bản ghi vào <c>pocStore</c>.</item>
/// </list>
/// </summary>
internal sealed class PocFeedBlock : PocObjectBlockModule
{
    /// <summary>Số bình luận cấp một dựng sẵn dưới mỗi bài; phần còn lại sau nút "View N more comments".</summary>
    internal const int ShownComments = 2;

    public override PocBlockInfo Info { get; } = new(PocBlockType.Feed, "Social feed")
    {
        ObjectBound = true,
        Component = "feed",
        Patterns = new[] { UxPattern.Feed },
        Assets = new[] { "styles/kit-social.css", "scripts/kit-social.js" },
        Prompt = "`object` (bài đăng), tuỳ chọn `field` (trường nội dung; mặc định đoạn văn đầu tiên), `columns` (1–2 thông tin phụ trên đầu thẻ — nhóm, phòng ban), `objects` (đối tượng bình luận / story nếu tên không tự nói): DÒNG BÀI kiểu mạng xã hội — dải story + ô \"What's on your mind?\" (nút tạo bài của màn), mỗi bài một thẻ: người đăng, giờ, ai được xem, nội dung, ảnh, bài chia sẻ lồng, dải đếm cảm xúc/bình luận, nút Thích (6 cảm xúc) / Bình luận / Chia sẻ, bình luận lồng 2 cấp lấy từ đối tượng bình luận; hành động khác của bài vào menu \"…\"; bài bị gỡ/ẩn chỉ hiện khi bật \"Show hidden posts\". Dữ liệu mẫu: ghi đủ người đăng + giờ đăng, và vài BÌNH LUẬN trỏ về bài."
    };

    protected override string RenderObject(PocRenderKit kit, PocBlock block, UxObject obj, PocScreenContext ctx, string id)
    {
        var model = kit.Model;
        var content = PocSocial.Content(obj, block.Field);
        var author = PocSocial.Author(obj);
        var posted = PocGalleryBlock.PostedAt(obj);
        var audience = PocSocial.Audience(obj);
        var media = PocSocial.Media(obj);
        var shared = PocSocial.Shared(obj);
        var pinned = PocSocial.Pinned(obj);
        var status = PocSpecModel.StatusField(obj);
        var key = PocSpecModel.KeyField(obj);
        var meta = CardFields(obj, block.Columns, new[] { content, author, audience, media, shared, pinned, posted }, max: 2);
        var group = meta.Select(n => PocSpecModel.Field(obj, n)!).FirstOrDefault(f => f.Type == UxFieldType.Reference);
        var facts = meta.Select(n => PocSpecModel.Field(obj, n)!).Where(f => f != group).ToList();
        var comments = PocSocial.Comments(model, obj, block.Objects);
        var reactions = PocSocial.ReactionsOf(model, obj);
        var story = PocSocial.Story(model, obj, block.Objects);

        // Hành động của màn mà dòng bài nhận: nút trên dòng + đầu khung chi tiết (bài không có trang chi tiết riêng),
        // nút tạo bài/story (ô soạn bài, ô "Create story"), các tác vụ xem (chính dòng bài) và khối story.
        var rowActions = ctx.Take(UxPlacement.Row);
        rowActions.AddRange(ctx.Take(UxPlacement.DetailHeader));
        var filters = ctx.Take(UxPlacement.Filter);
        var compose = TakeCreate(kit, ctx, obj);
        var storyCreate = story == null ? new List<UxAction>() : TakeCreate(kit, ctx, story);
        var storySection = ctx.Pending.Where(a => a.Placement == UxPlacement.Section && story != null && !kit.IsAutomatic(a)
                                                  && (kit.Model.Task(a.Task) is { } t && PocSpecModel.SameName(t.Object, story.Name) || a.Label.Contains("stor", StringComparison.OrdinalIgnoreCase))).ToList();
        ctx.Pending.RemoveAll(storySection.Contains);

        var roles = rowActions.ToDictionary(a => a, a => PocSocial.RoleOf(a, model.Task(a.Task)));
        // Bình luận chỉ thành nút của thanh khi có đối tượng bình luận để ghi vào; không thì nó là việc thường (form).
        if (comments == null)
            foreach (var a in roles.Keys.Where(a => roles[a] == PocSocial.Role.Comment).ToList())
                roles[a] = PocSocial.Role.Other;
        // MỘT nút mỗi vai: thiết kế có hai tác vụ bình luận ("Add Comment" + "Reply to Comment") thì thanh vẫn một nút
        // Comment — nhãn của tác vụ cùng vai thứ hai đi theo nút đầu dạng chữ ẩn (audit, UAT), việc trả lời đã có link
        // "Reply" dưới từng bình luận. Ca gốc: E2E "Bosch Connect" v2, thanh dưới bài có hai nút "Comment".
        var bar = rowActions.Where(a => roles[a] != PocSocial.Role.Other).GroupBy(a => roles[a]).Select(g => g.First()).ToList();
        var also = rowActions.Where(a => roles[a] != PocSocial.Role.Other && !bar.Contains(a))
            .GroupBy(a => roles[a]).ToDictionary(g => g.Key, g => g.Select(a => a.Label).ToList());
        var more = rowActions.Where(a => roles[a] == PocSocial.Role.Other).ToList();

        var records = kit.Records(obj);
        var live = status == null ? new List<string>() : LiveStates(rowActions);
        bool IsLive(string state) => live.Count == 0 || live.Any(s => PocSpecModel.SameName(s, state));
        string StateOf(IReadOnlyDictionary<string, JsonElement> r) => status == null ? string.Empty : PocSpecModel.Raw(r, status.Name);
        var ordered = PocSocial.Newest(records, posted, pinned);
        var hiddenCount = ordered.Count(r => !IsLive(StateOf(r)));

        var commentRecords = comments == null ? new List<IReadOnlyDictionary<string, JsonElement>>() : kit.Records(comments.Value.Child);
        var commentText = comments == null ? null : PocSocial.Content(comments.Value.Child, null);
        var commentAuthor = comments == null ? null : PocSocial.Author(comments.Value.Child);
        var commentPosted = comments == null ? null : PocGalleryBlock.PostedAt(comments.Value.Child);
        var commentParent = comments == null ? null : PocSocial.Parent(comments.Value.Child);
        var reactionRecords = reactions == null ? new List<IReadOnlyDictionary<string, JsonElement>>() : kit.Records(reactions.Value.Child);

        var spec = new
        {
            key = key == null ? null : FieldKey(key),
            content = content == null ? null : FieldKey(content),
            author = author == null ? null : FieldKey(author),
            posted = posted == null ? null : FieldKey(posted),
            audience = audience == null ? null : FieldKey(audience),
            audienceIcons = audience == null ? null : OptionsOf(audience).Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(o => o, PocSocial.AudienceIcon),
            media = media == null ? null : FieldKey(media),
            shared = shared == null ? null : FieldKey(shared),
            pinned = pinned == null ? null : FieldKey(pinned),
            status = status == null ? null : FieldKey(status),
            group = group == null ? null : FieldKey(group),
            facts = facts.Select(FieldKey).ToList(),
            live,
            comments = comments == null ? null : new
            {
                entity = Entity(comments.Value.Child),
                link = FieldKey(comments.Value.Link),
                text = commentText == null ? null : FieldKey(commentText),
                author = commentAuthor == null ? null : FieldKey(commentAuthor),
                posted = commentPosted == null ? null : FieldKey(commentPosted),
                parent = commentParent == null ? null : FieldKey(commentParent)
            },
            reactions = reactions == null ? null : new
            {
                entity = Entity(reactions.Value.Child),
                link = FieldKey(reactions.Value.Link),
                type = FieldKey(reactions.Value.Type)
            }
        };

        var sb = new StringBuilder("<div class=\"feed\" id=\"").Append(id).Append("\" data-poc-object=\"").Append(E(obj.Name))
            .Append("\" data-poc-entity=\"").Append(E(Entity(obj))).Append("\" data-feed=\"").Append(E(JsonSerializer.Serialize(spec))).Append("\">");
        foreach (var label in filters.Select(a => a.Label))
            sb.Append("<span class=\"visually-hidden\">").Append(E(label)).Append("</span>");

        if (story != null && (storyCreate.Count > 0 || kit.Records(story).Count > 0))
            sb.Append(Stories(kit, story, storyCreate, storySection, ctx));
        if (compose.Count > 0)
            sb.Append(Composer(kit, compose, ctx));
        if (hiddenCount > 0)
            sb.Append("<label class=\"feed-hidden-switch form-check form-switch\"><input class=\"form-check-input\" type=\"checkbox\" role=\"switch\" data-feed-all data-no-toast> Show hidden posts <span class=\"feed-hidden-count\">")
              .Append(hiddenCount).Append("</span></label>");

        sb.Append("<div class=\"feed-list\" id=\"").Append(id).Append("-list\" role=\"feed\" aria-label=\"").Append(E(Plural(obj.Name))).Append("\">");
        if (records.Count == 0)
            sb.Append(EmptyState("No " + Plural(obj.Name).ToLowerInvariant() + " yet", "Posts appear here as soon as someone shares something."));
        foreach (var record in ordered)
        {
            var state = StateOf(record);
            var postId = RowId(obj, record);
            sb.Append("<article class=\"feed-card\" data-id=\"").Append(E(postId)).Append('"');
            if (state.Length > 0)
                sb.Append(" data-state=\"").Append(E(state)).Append('"');
            sb.Append(" aria-label=\"").Append(E(Who(author, record) is { Length: > 0 } who ? "Post by " + who : obj.Name)).Append('"');
            if (!IsLive(state))
                sb.Append(" hidden");
            sb.Append('>');

            sb.Append(Head(kit, obj, record, author, group, posted, audience, pinned, state, IsLive(state)));
            if (more.Count > 0)
                sb.Append(MoreMenu(kit, ctx, more, state));
            sb.Append("</header>");
            sb.Append(Body(kit, obj, record, content, media, facts, shared));

            var mine = commentRecords.Where(c => comments != null
                && kit.ReferencedId(obj, PocSpecModel.Raw(c, comments.Value.Link.Name)) == postId).ToList();
            var reacts = reactionRecords.Where(r => reactions != null
                && kit.ReferencedId(obj, PocSpecModel.Raw(r, reactions.Value.Link.Name)) == postId).ToList();
            sb.Append(Stats(reacts, reactions?.Type, mine.Count));
            if (bar.Count > 0)
                sb.Append("<div class=\"feed-bar\">").Append(string.Concat(bar.Select(a => BarButton(kit, a, roles[a], state, also.GetValueOrDefault(roles[a]))))).Append("</div>");
            if (comments != null)
                sb.Append(Thread(kit, comments.Value.Child, mine, commentText, commentAuthor, commentPosted, commentParent));
            sb.Append("</article>");
        }
        sb.Append("</div>");

        // Nút của thẻ mới (runtime dựng thẻ cho bài vừa đăng): chép từ đây như gallery chép thanh nút của thẻ.
        if (rowActions.Count > 0)
        {
            sb.Append("<template data-poc-row-actions>");
            if (more.Count > 0)
                sb.Append(MoreMenu(kit, ctx, more, null));
            sb.Append("<div class=\"feed-bar\">").Append(string.Concat(bar.Select(a => BarButton(kit, a, roles[a], null, also.GetValueOrDefault(roles[a]))))).Append("</div></template>");
        }
        sb.Append("</div>\n");
        // Không có bài nào thì nhãn hành động vẫn phải có trên màn (audit, đặc tả bàn giao, kịch bản UAT).
        if (rowActions.Count > 0 && records.Count == 0)
            sb.Append("<div hidden>").Append(kit.ActionBar(rowActions, ctx, small: true)).Append("</div>");
        kit.Hooks.Add($"'{ctx.Screen.Name}': feed #{id} (posts article.feed-card[data-id] in #{id}-list; comments li.feed-comment[data-id]; the like/comment/share buttons carry data-feed-act)");
        return sb.ToString();
    }

    /// <summary>Trạng thái "đang sống" của bài: các trạng thái mà nút của bài chờ (<c>when</c>). Rỗng ⇒ mọi bài đều hiện.</summary>
    internal static List<string> LiveStates(IEnumerable<UxAction> rowActions) =>
        rowActions.Where(a => !string.IsNullOrWhiteSpace(a.WhenState))
            .Select(a => a.WhenState.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Lấy khỏi đầu màn các nút TẠO bản ghi của <paramref name="target"/> (thanh công cụ) — chúng thuộc ô soạn bài / ô story.</summary>
    private static List<UxAction> TakeCreate(PocRenderKit kit, PocScreenContext ctx, UxObject target)
    {
        var taken = ctx.Pending.Where(a => a.Placement == UxPlacement.Toolbar && kit.Model.Task(a.Task) is { Kind: UxTaskKind.Create } t
                                           && PocSpecModel.SameName(t.Object, target.Name) && !kit.IsAutomatic(a)).ToList();
        ctx.Pending.RemoveAll(taken.Contains);
        return taken;
    }

    private static string Who(UxField? author, IReadOnlyDictionary<string, JsonElement> record) =>
        author == null ? string.Empty : PocSpecModel.Raw(record, author.Name);

    private static string Avatar(string name, string extra = "") =>
        "<span class=\"avatar feed-avatar" + extra + "\" aria-hidden=\"true\">" + E(name.Length > 0 ? Initials(name) : "?") + "</span>";

    /// <summary>Ảnh đại diện của chính người xem (ô soạn bài, ô bình luận): biểu tượng người, không phải chữ "YO" của "You".</summary>
    private static string SelfAvatar(string extra) =>
        "<span class=\"avatar feed-avatar is-self" + extra + "\" aria-hidden=\"true\"><i class=\"bi bi-person-fill\"></i></span>";

    /// <summary>Ô soạn bài: ảnh đại diện + ô giả "What's on your mind?" (bấm = nút tạo bài thật) + nút tạo bài của thiết kế.</summary>
    private static string Composer(PocRenderKit kit, List<UxAction> compose, PocScreenContext ctx)
    {
        var sb = new StringBuilder("<div class=\"feed-composer\">").Append(SelfAvatar(string.Empty))
            .Append("<button type=\"button\" class=\"feed-composer-input\" data-feed-compose data-no-toast>What's on your mind?</button><div class=\"feed-composer-actions\">");
        foreach (var action in compose)
            sb.Append(kit.Button(action, ctx, small: true, extraClass: null));
        return sb.Append("</div></div>").ToString();
    }

    /// <summary>Dải story: ô "tạo story" (nút của thiết kế) rồi mỗi story một ô tròn ảnh đại diện + chú thích.</summary>
    private static string Stories(PocRenderKit kit, UxObject story, List<UxAction> create, List<UxAction> sections, PocScreenContext ctx)
    {
        var author = PocSocial.Author(story);
        var caption = PocSpecModel.TitleField(story) ?? PocSocial.Content(story, null);
        var label = sections.FirstOrDefault()?.Label ?? Plural(story.Name);
        var sb = new StringBuilder("<div class=\"feed-stories\" role=\"list\" aria-label=\"").Append(E(label)).Append("\" data-feed-stories=\"").Append(E(Entity(story))).Append("\">");
        foreach (var section in sections)
            sb.Append("<span class=\"visually-hidden\">").Append(E(section.Label)).Append("</span>");
        if (create.Count > 0)
        {
            sb.Append("<div class=\"feed-story feed-story-new\" role=\"listitem\"><span class=\"feed-story-plus\" aria-hidden=\"true\"><i class=\"bi bi-plus-lg\"></i></span>");
            foreach (var action in create)
                sb.Append(kit.Button(action, ctx, small: true, extraClass: "feed-story-btn"));
            sb.Append("</div>");
        }
        foreach (var record in kit.Records(story))
        {
            var who = Who(author, record);
            var text = caption == null ? string.Empty : PocSpecModel.Raw(record, caption.Name);
            sb.Append("<button type=\"button\" class=\"feed-story gal-tone-").Append(PocGalleryBlock.Tone(who)).Append("\" role=\"listitem\" data-id=\"")
              .Append(E(RowId(story, record))).Append("\" data-feed-story data-no-toast>")
              .Append(Avatar(who, " feed-story-avatar")).Append("<span class=\"feed-story-caption\">").Append(E(text.Length > 0 ? text : who)).Append("</span>")
              .Append("<span class=\"feed-story-who\">").Append(E(who)).Append("</span></button>");
        }
        return sb.Append("</div>").ToString();
    }

    private static string Head(PocRenderKit kit, UxObject obj, IReadOnlyDictionary<string, JsonElement> record, UxField? author, UxField? group,
        UxField? posted, UxField? audience, UxField? pinned, string state, bool live)
    {
        var who = Who(author, record);
        var sb = new StringBuilder("<header class=\"feed-head\">").Append(Avatar(who)).Append("<div class=\"feed-who\"><div class=\"feed-line\"><span class=\"feed-author\">")
            .Append(E(who.Length > 0 ? who : Label(obj, record))).Append("</span>");
        if (group != null && PocSpecModel.Raw(record, group.Name) is { Length: > 0 } g)
            sb.Append("<span class=\"feed-in\"><i class=\"bi bi-caret-right-fill\" aria-hidden=\"true\"></i>").Append(E(kit.ReferenceTitle(group, g) ?? g)).Append("</span>");
        sb.Append("</div><div class=\"feed-sub\">");
        if (pinned != null && PocSocial.IsOn(PocSpecModel.Raw(record, pinned.Name)))
            sb.Append("<span class=\"feed-pin\"><i class=\"bi bi-pin-angle-fill\" aria-hidden=\"true\"></i>").Append(PocSocial.PinLabel(pinned)).Append("</span>");
        var when = PocSocial.When(posted, record);
        if (when.Length > 0)
            sb.Append("<time class=\"feed-time\" datetime=\"").Append(E(PocSpecModel.Raw(record, posted!.Name))).Append("\">").Append(E(when)).Append("</time>");
        if (audience != null && PocSpecModel.Raw(record, audience.Name) is { Length: > 0 } a)
            sb.Append("<i class=\"bi bi-").Append(PocSocial.AudienceIcon(a)).Append(" feed-audience\" role=\"img\" aria-label=\"").Append(E(a)).Append("\" title=\"").Append(E(a)).Append("\"></i>");
        // Trạng thái chỉ hiện khi nó là CHUYỆN của bài (đang ẩn, bị gỡ, chờ duyệt) — bài bình thường không mang badge.
        if (!live && state.Length > 0)
            sb.Append(Badge(state));
        return sb.Append("</div></div>").ToString();
    }

    private static string Body(PocRenderKit kit, UxObject obj, IReadOnlyDictionary<string, JsonElement> record, UxField? content, UxField? media,
        List<UxField> facts, UxField? shared)
    {
        var sb = new StringBuilder();
        var text = content == null ? string.Empty : PocSpecModel.Raw(record, content.Name);
        if (text.Length > 0)
            sb.Append("<div class=\"feed-text\">").Append(E(text)).Append("</div>");
        var lines = facts.Select(f => PocSpecModel.Display(f, PocSpecModel.Raw(record, f.Name))).Where(v => v.Length > 0).ToList();
        if (lines.Count > 0)
            sb.Append("<div class=\"feed-facts\">").Append(string.Join(" · ", lines.Select(E))).Append("</div>");
        if (shared != null && PocSpecModel.Raw(record, shared.Name) is { Length: > 0 } raw)
        {
            var origin = kit.ReferencedId(obj, raw) is { } sid ? kit.Records(obj).FirstOrDefault(r => RowId(obj, r) == sid) : null;
            sb.Append("<div class=\"feed-shared\">");
            if (origin != null)
            {
                var author = PocSocial.Author(obj);
                sb.Append("<div class=\"feed-line\">").Append(Avatar(Who(author, origin), " feed-avatar-sm")).Append("<span class=\"feed-author\">")
                  .Append(E(Who(author, origin))).Append("</span></div><div class=\"feed-text\">")
                  .Append(E(content == null ? Label(obj, origin) : PocSpecModel.Raw(origin, content.Name))).Append("</div>");
            }
            else
                sb.Append("<div class=\"feed-text\">").Append(E(raw)).Append("</div>");
            sb.Append("</div>");
        }
        if (media != null && PocSpecModel.Raw(record, media.Name) is { Length: > 0 } files)
        {
            var names = files.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var shown = names.Take(4).ToList();
            sb.Append("<div class=\"feed-media feed-media-").Append(shown.Count).Append("\">");
            for (var i = 0; i < shown.Count; i++)
            {
                sb.Append("<div class=\"feed-photo gal-tone-").Append(PocGalleryBlock.Tone(shown[i])).Append("\" title=\"").Append(E(shown[i])).Append("\"><i class=\"bi bi-image\" aria-hidden=\"true\"></i>");
                if (i == shown.Count - 1 && names.Length > shown.Count)
                    sb.Append("<span class=\"feed-photo-more\">+").Append(names.Length - shown.Count).Append("</span>");
                sb.Append("</div>");
            }
            sb.Append("</div>");
        }
        return sb.ToString();
    }

    /// <summary>Dải đếm dưới bài: tối đa ba biểu tượng cảm xúc nhiều nhất + tổng, và số bình luận bên phải.</summary>
    private static string Stats(List<IReadOnlyDictionary<string, JsonElement>> reacts, UxField? type, int comments)
    {
        var sb = new StringBuilder("<div class=\"feed-stats\"><span class=\"feed-reacts\" data-feed-reacts>");
        if (reacts.Count > 0)
        {
            var top = reacts.GroupBy(r => type == null ? "Like" : PocSpecModel.Raw(r, type.Name), StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Take(3).Select(g => Emoji(g.Key));
            sb.Append("<span class=\"feed-emojis\" aria-hidden=\"true\">").Append(string.Concat(top.Select(e => "<span>" + e + "</span>"))).Append("</span>")
              .Append("<span class=\"feed-react-count\">").Append(reacts.Count).Append("</span>");
        }
        sb.Append("</span><span class=\"feed-counts\">");
        if (comments > 0)
            sb.Append("<button type=\"button\" class=\"feed-count-btn\" data-feed-show-comments data-no-toast>").Append(comments).Append(comments == 1 ? " comment" : " comments").Append("</button>");
        return sb.Append("</span></div>").ToString();
    }

    /// <summary>Biểu tượng của một loại cảm xúc (tên tiếng Anh hoặc tiếng Việt); loại lạ dùng biểu tượng Thích.</summary>
    internal static string Emoji(string type)
    {
        var hit = PocSocial.Reactions.FirstOrDefault(r => PocSpecModel.SameName(r.Name, type));
        if (hit.Name != null)
            return hit.Emoji;
        var v = type.ToLowerInvariant();
        return v.Contains("yêu") ? "❤️" : v.Contains("buồn") ? "😢" : v.Contains("phẫn") || v.Contains("giận") ? "😡" : "👍";
    }

    /// <summary>
    /// Nút của thanh dưới bài. Chữ nổi là động từ quen của mạng xã hội (Like / Comment / Share); nhãn của thiết kế
    /// (vd "React to Post") đi kèm dạng chữ ẩn + title — audit và kịch bản UAT tìm thấy đúng nhãn, người xem thấy nút
    /// quen. Không mang <c>data-poc-entity</c>: runtime của dòng bài (kit-social.js) tự làm việc của nút, bộ xử lý
    /// mặc định của hành động không chạy chồng lên.
    /// </summary>
    private static string BarButton(PocRenderKit kit, UxAction action, PocSocial.Role role, string? state, List<string>? also = null)
    {
        var task = kit.Model.Task(action.Task);
        var (icon, word) = role switch
        {
            PocSocial.Role.Like => ("hand-thumbs-up", "Like"),
            PocSocial.Role.Comment => ("chat", "Comment"),
            _ => ("share", "Share")
        };
        var sb = new StringBuilder("<button type=\"button\" class=\"feed-act\" data-feed-act=\"").Append(role.ToString().ToLowerInvariant())
            .Append("\" data-poc-action=\"").Append(E(action.Task)).Append('"');
        if (task?.Kind is { Length: > 0 } kind)
            sb.Append(" data-poc-kind=\"").Append(kind).Append('"');
        if (!string.IsNullOrWhiteSpace(action.WhenState))
        {
            sb.Append(" data-when=\"").Append(E(action.WhenState)).Append('"');
            if (state != null && !PocSpecModel.SameName(state, action.WhenState))
                sb.Append(" hidden");
        }
        sb.Append(" title=\"").Append(E(action.Label)).Append("\" data-no-toast><i class=\"bi bi-").Append(icon).Append("\" aria-hidden=\"true\"></i><span class=\"feed-act-word\">")
          .Append(word).Append("</span>");
        if (!PocSpecModel.SameName(word, action.Label))
            sb.Append("<span class=\"visually-hidden\"> (").Append(E(action.Label)).Append(")</span>");
        foreach (var label in also ?? new List<string>())
            sb.Append("<span class=\"visually-hidden\"> (").Append(E(label)).Append(")</span>");
        if (role == PocSocial.Role.Like)
        {
            sb.Append("<span class=\"feed-picker\" role=\"group\" aria-label=\"Reactions\">");
            foreach (var (name, emoji) in PocSocial.Reactions)
                sb.Append("<span class=\"feed-pick\" data-feed-react=\"").Append(name).Append("\" role=\"button\" tabindex=\"-1\" title=\"").Append(name).Append("\">").Append(emoji).Append("</span>");
            sb.Append("</span>");
        }
        return sb.Append("</button>").ToString();
    }

    /// <summary>Menu "…" ở góc thẻ: mọi hành động khác của bài (báo cáo, sửa, xoá, ghim…), hiện theo trạng thái như nút trên dòng.</summary>
    private static string MoreMenu(PocRenderKit kit, PocScreenContext ctx, List<UxAction> actions, string? state)
    {
        bool Shows(UxAction a) => state == null || string.IsNullOrWhiteSpace(a.WhenState) || PocSpecModel.SameName(state, a.WhenState);
        var sb = new StringBuilder("<div class=\"dropdown feed-more\"").Append(actions.Any(Shows) ? string.Empty : " hidden")
            .Append("><button type=\"button\" class=\"btn btn-sm feed-more-btn\" data-bs-toggle=\"dropdown\" aria-expanded=\"false\" aria-label=\"More actions\" title=\"More actions\" data-no-toast><i class=\"bi bi-three-dots\"></i></button><ul class=\"dropdown-menu dropdown-menu-end\">");
        foreach (var action in actions)
            sb.Append("<li>").Append(kit.Button(action, ctx, small: true, "dropdown-item", state)).Append("</li>");
        return sb.Append("</ul></div>").ToString();
    }

    /// <summary>Luồng bình luận của một bài: bình luận cấp một mới nhất cuối, trả lời lồng dưới cha, ô viết bình luận.</summary>
    private static string Thread(PocRenderKit kit, UxObject child, List<IReadOnlyDictionary<string, JsonElement>> mine,
        UxField? text, UxField? author, UxField? posted, UxField? parent)
    {
        string? ParentId(IReadOnlyDictionary<string, JsonElement> c) =>
            parent == null ? null : kit.ReferencedId(child, PocSpecModel.Raw(c, parent.Name));
        var ids = mine.Select(c => RowId(child, c)).ToHashSet(StringComparer.Ordinal);
        var top = mine.Where(c => ParentId(c) is not { } p || !ids.Contains(p))
            .OrderBy(c => posted == null ? string.Empty : PocSpecModel.Raw(c, posted.Name), StringComparer.Ordinal).ToList();
        var sb = new StringBuilder("<div class=\"feed-comments\">");
        if (top.Count > ShownComments)
            sb.Append("<button type=\"button\" class=\"feed-more-comments\" data-feed-more-comments data-no-toast>View ")
              .Append(top.Count - ShownComments).Append(top.Count - ShownComments == 1 ? " more comment" : " more comments").Append("</button>");
        sb.Append("<ul class=\"feed-thread\">");
        for (var i = 0; i < top.Count; i++)
        {
            var c = top[i];
            var replies = mine.Where(r => ParentId(r) == RowId(child, c))
                .OrderBy(r => posted == null ? string.Empty : PocSpecModel.Raw(r, posted.Name), StringComparer.Ordinal).ToList();
            sb.Append(Comment(child, c, text, author, posted, i < top.Count - ShownComments, replies));
        }
        sb.Append("</ul><form class=\"feed-reply-box\" data-feed-comment-form>").Append(SelfAvatar(" feed-avatar-sm"))
          .Append("<input class=\"form-control form-control-sm\" type=\"text\" name=\"comment\" placeholder=\"Write a comment…\" aria-label=\"Write a comment\" autocomplete=\"off\" data-no-toast>")
          .Append("<button type=\"submit\" class=\"feed-send\" aria-label=\"Post comment\" title=\"Post comment\" data-no-toast><i class=\"bi bi-send-fill\" aria-hidden=\"true\"></i></button></form>");
        return sb.Append("</div>").ToString();
    }

    private static string Comment(UxObject child, IReadOnlyDictionary<string, JsonElement> c, UxField? text, UxField? author, UxField? posted, bool collapsed,
        List<IReadOnlyDictionary<string, JsonElement>> replies)
    {
        var who = Who(author, c);
        var sb = new StringBuilder("<li class=\"feed-comment\" data-id=\"").Append(E(RowId(child, c))).Append('"').Append(collapsed ? " hidden" : string.Empty).Append('>')
            .Append(Avatar(who, " feed-avatar-sm")).Append("<div class=\"feed-comment-main\"><div class=\"feed-bubble\"><span class=\"feed-author\">").Append(E(who.Length > 0 ? who : "Member"))
            .Append("</span> ").Append(E(text == null ? string.Empty : PocSpecModel.Raw(c, text.Name))).Append("</div><div class=\"feed-cmeta\">");
        var when = PocSocial.When(posted, c);
        if (when.Length > 0)
            sb.Append("<time class=\"feed-time\" datetime=\"").Append(E(PocSpecModel.Raw(c, posted!.Name))).Append("\">").Append(E(when)).Append("</time>");
        sb.Append("<button type=\"button\" class=\"feed-link\" data-feed-reply data-no-toast>Reply</button></div>");
        if (replies.Count > 0)
            sb.Append("<ul class=\"feed-thread feed-replies\">").Append(string.Concat(replies.Select(r => Comment(child, r, text, author, posted, false, new())))).Append("</ul>");
        return sb.Append("</div></li>").ToString();
    }

    public override PocBlockShape Shape(PocRenderKit kit, PocBlock block, UxObject? target) =>
        target == null ? PocBlockShape.None : PocBlockShape.OfFields(block.Columns.Where(c => PocSpecModel.Field(target, c) != null).ToList());

    public override void WriteHandoff(StringBuilder sb, PocRenderedBlock block, UxObject? target)
    {
        if (target == null)
            return;
        var content = PocSocial.Content(target, block.Source.Field);
        sb.AppendLine("  - A social feed, one card per record, newest first (pinned first): author avatar and name, group, relative time (\"2 h\"), an audience icon, "
                      + (content == null ? "the text" : content.Name) + ", photos (grid of up to 4, \"+N\"), a shared post nested inside.");
        sb.AppendLine("  - Under the post: reaction icons + count and the comment count; a Like / Comment / Share bar — Like opens six reactions (Like, Love, Haha, Wow, Sad, Angry) on hover or long press.");
        sb.AppendLine("  - Comments under the post (two newest, \"View N more comments\"), replies nested one level, a \"Write a comment…\" box that posts on Enter.");
        sb.AppendLine("  - Every other action of the post (report, edit, delete, pin…) sits in the card's \"…\" menu, by status. Removed / hidden posts are not in the feed; moderators turn on \"Show hidden posts\".");
        sb.AppendLine("  - Above the feed: a stories strip (with \"create story\") and a \"What's on your mind?\" composer that opens the create-post form. One column, max ~680px, centred; full width on a phone.");
    }
}
