using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using static ICOGenerator.Services.Poc.Spec.Blocks.PocRenderKit;
using static ICOGenerator.Services.Poc.Spec.PocSpecNames;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>
/// Khối <c>profile</c> — TRANG CÁ NHÂN: cột trái là danh bạ người (ô tìm + danh sách), bên phải là trang của người đang
/// chọn — ảnh bìa, ảnh đại diện tròn đè lên bìa, tên, dòng phụ (chức danh · phòng ban · nơi làm), các nút của thiết kế
/// (Add Friend, Message, Edit Profile… theo trạng thái), rồi tab <b>About</b> (mọi thông tin của hồ sơ) và mỗi đối tượng
/// liên quan một tab liệt kê bản ghi CỦA người đó (bài đã đăng, nhóm, lời mời kết bạn…).
///
/// <para>
/// Bản ghi "của người đó" = bản ghi có một trường người mang đúng tên người đó (Created By, Recipient…) hoặc một trường
/// tham chiếu trỏ về hồ sơ. Tab lấy từ <c>objects</c> của khối; không khai thì các đối tượng có bản ghi khớp, tối đa ba.
/// </para>
/// <para>
/// Ca gốc: E2E "Bosch Connect" — người dùng chốt trang cá nhân (ảnh bìa, ảnh đại diện, chức danh, phòng ban, bạn bè, bài
/// đã đăng, nhóm) mà ứng dụng chỉ có bảng danh sách và trang chi tiết dạng nhãn/giá trị.
/// </para>
/// </summary>
internal sealed class PocProfileBlock : PocObjectBlockModule
{
    /// <summary>Số tab bản ghi liên quan tự chọn khi khối không khai <c>objects</c>.</summary>
    internal const int MaxTabs = 3;

    /// <summary>Số bản ghi mỗi tab dựng sẵn (phần còn lại đếm ở đầu tab).</summary>
    internal const int TabRows = 5;

    private static readonly Regex AvatarWords = new(@"(avatar|photo|picture|ảnh đại diện|ảnh chân dung)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex CoverWords = new(@"(cover|banner|ảnh bìa)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex PersonWords = new(@"\b(employee|user|person|member|staff|owner|nhân viên|người dùng|thành viên)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public override PocBlockInfo Info { get; } = new(PocBlockType.Profile, "Profile page")
    {
        ObjectBound = true,
        Component = "profile",
        Patterns = new[] { UxPattern.Profile },
        Assets = new[] { "styles/kit-social.css", "scripts/kit-social.js" },
        Prompt = "`object` (hồ sơ người), tuỳ chọn `columns` (dòng phụ dưới tên — chức danh, phòng ban, nơi làm), `objects` (các đối tượng thành tab bản ghi của người đó — bài đăng, nhóm, bạn bè): TRANG CÁ NHÂN — danh bạ người bên trái, trang của người đang chọn: ảnh bìa, ảnh đại diện, tên, dòng phụ, nút của màn (kết bạn, nhắn tin, sửa hồ sơ), tab About + mỗi đối tượng liên quan một tab (bản ghi có trường người mang tên người đó hoặc tham chiếu về hồ sơ). Dữ liệu mẫu: tên người trong hồ sơ trùng ĐÚNG tên người đăng/người tạo ở các đối tượng khác để tab có bản ghi."
    };

    /// <summary>Trường TÊN NGƯỜI của hồ sơ: trường người (không hệ thống) tên Employee/User/Member…, rồi tiêu đề.</summary>
    internal static UxField? Person(UxObject obj) =>
        obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.User && !f.System && PersonWords.IsMatch(f.Name))
        ?? obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.User && !f.System)
        ?? PocSpecModel.TitleField(obj)
        ?? PocSpecModel.KeyField(obj);

    internal static UxField? AvatarField(UxObject obj) => obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.File && AvatarWords.IsMatch(f.Name));

    internal static UxField? CoverField(UxObject obj) => obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.File && CoverWords.IsMatch(f.Name));

    protected override string RenderObject(PocRenderKit kit, PocBlock block, UxObject obj, PocScreenContext ctx, string id)
    {
        var person = Person(obj);
        var avatar = AvatarField(obj);
        var cover = CoverField(obj);
        var status = PocSpecModel.StatusField(obj);
        var subs = SubFields(obj, block, person);
        var records = kit.Records(obj);
        var related = Related(kit, block, obj, person, records);

        var actions = ctx.Take(UxPlacement.Row);
        actions.AddRange(ctx.Take(UxPlacement.DetailHeader));
        // "View Profile" trên chính trang cá nhân là nút không làm gì: thành chữ ẩn (audit, UAT), không thành nút.
        var views = actions.Where(a => kit.IsKind(a, UxTaskKind.View) || kit.IsKind(a, UxTaskKind.Browse)).ToList();
        actions.RemoveAll(views.Contains);
        var filters = ctx.Take(UxPlacement.Filter);

        var spec = new
        {
            person = person == null ? null : FieldKey(person),
            status = status == null ? null : FieldKey(status),
            subs = subs.Select(n => FieldKey(PocSpecModel.Field(obj, n)!)).ToList()
        };
        var sb = new StringBuilder("<div class=\"prof\" id=\"").Append(id).Append("\" data-poc-object=\"").Append(E(obj.Name))
            .Append("\" data-poc-entity=\"").Append(E(Entity(obj))).Append("\" data-profile=\"").Append(E(JsonSerializer.Serialize(spec))).Append("\">");
        foreach (var label in filters.Concat(views).Select(a => a.Label))
            sb.Append("<span class=\"visually-hidden\">").Append(E(label)).Append("</span>");

        sb.Append("<aside class=\"prof-people\"><div class=\"search-box\"><i class=\"bi bi-search\" aria-hidden=\"true\"></i><input class=\"form-control\" type=\"search\" data-prof-search placeholder=\"Search people\" aria-label=\"Search people\"></div><ul class=\"prof-list\" role=\"list\">");
        for (var i = 0; i < records.Count; i++)
        {
            var name = NameOf(obj, person, records[i]);
            var line = Clip(SubLines(obj, records[i], subs).FirstOrDefault() ?? string.Empty);
            sb.Append("<li><button type=\"button\" class=\"prof-person").Append(i == 0 ? " is-on" : string.Empty).Append("\" data-id=\"").Append(E(RowId(obj, records[i]))).Append('"')
              .Append(i == 0 ? " aria-current=\"true\"" : string.Empty).Append(" data-no-toast><span class=\"avatar gal-tone-").Append(PocGalleryBlock.Tone(name)).Append("\" aria-hidden=\"true\">")
              .Append(E(Initials(name))).Append("</span><span class=\"prof-person-main\"><span class=\"prof-person-name\">").Append(E(name)).Append("</span><span class=\"prof-person-sub\">")
              .Append(E(line)).Append("</span></span></button></li>");
        }
        sb.Append("</ul></aside><div class=\"prof-pages\">");
        if (records.Count == 0)
            sb.Append(EmptyState("No profiles yet", "Profiles appear here as soon as people join."));
        for (var i = 0; i < records.Count; i++)
            sb.Append(Page(kit, ctx, obj, records[i], person, avatar, cover, status, subs, related, actions, id, i == 0));
        sb.Append("</div>");
        if (actions.Count > 0)
            sb.Append("<template data-poc-row-actions>").Append(kit.ActionBar(actions, ctx, small: false)).Append("</template>");
        sb.Append("</div>\n");
        if (actions.Count > 0 && records.Count == 0)
            sb.Append("<div hidden>").Append(kit.ActionBar(actions, ctx, small: true)).Append("</div>");
        kit.Hooks.Add($"'{ctx.Screen.Name}': profile #{id} (people button.prof-person[data-id]; one .prof-page[data-id] per profile, tabs [data-prof-tab])");
        return sb.ToString();
    }

    /// <summary>
    /// Dòng phụ dưới tên: <c>columns</c> khai báo, không thì tối đa ba trường ngắn người dùng nhập (chữ, lựa chọn, tham
    /// chiếu) theo thứ tự của hồ sơ — chức danh, phòng ban, nơi làm. Khác <see cref="PocRenderKit.CardFields"/>: tên của
    /// hồ sơ là trường NGƯỜI, nên trường chữ đầu tiên (thường là chức danh) không bị coi là tiêu đề mà bỏ đi.
    /// </summary>
    internal static List<string> SubFields(UxObject obj, PocBlock block, UxField? person)
    {
        if (block.Columns.Count > 0)
            return block.Columns.Select(c => PocSpecModel.Field(obj, c)?.Name).OfType<string>().ToList();
        // Quyền xem hồ sơ (Visibility) là cài đặt, không phải thông tin về người — ca E2E "Bosch Connect" v2: dòng phụ
        // dưới tên là "Friends Only". Không có trường ngắn nào thì đoạn giới thiệu (Bio) làm dòng phụ.
        var audience = PocSocial.Audience(obj);
        var shortOnes = obj.Fields.Where(f => f != person && f != audience && !f.System && f != PocSpecModel.StatusField(obj)
                                              && f.Type is UxFieldType.Text or UxFieldType.Enum or UxFieldType.Reference)
            .OrderBy(f => f.Type == UxFieldType.Enum ? 1 : 0).Take(3).Select(f => f.Name).ToList();
        if (shortOnes.Count > 0)
            return shortOnes;
        var bio = obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.LongText && !f.System);
        return bio == null ? new List<string>() : new List<string> { bio.Name };
    }

    /// <summary>Dòng phụ ngắn: một giá trị dài (đoạn giới thiệu) cắt ở 110 ký tự.</summary>
    internal static string Clip(string text) => text.Length > 110 ? text[..107].TrimEnd() + "…" : text;

    private static readonly Regex AddresseeWords = new(@"\b(recipient|receiver|addressee|to user|invitee|người nhận)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static string NameOf(UxObject obj, UxField? person, IReadOnlyDictionary<string, JsonElement> record)
    {
        var name = person == null ? string.Empty : PocSpecModel.Raw(record, person.Name);
        return name.Length > 0 ? name : Label(obj, record);
    }

    internal sealed record RelatedObject(UxObject Object, List<UxField> Links);

    /// <summary>
    /// Đối tượng thành tab: các đối tượng khối khai ở <c>objects</c>; không khai thì mọi đối tượng (trừ hồ sơ) có trường
    /// người hoặc tham chiếu về hồ sơ VÀ có ít nhất một bản ghi khớp một người trong dữ liệu mẫu — tối đa
    /// <see cref="MaxTabs"/>, đối tượng nhiều bản ghi khớp trước.
    /// </summary>
    internal static List<RelatedObject> Related(PocRenderKit kit, PocBlock block, UxObject obj, UxField? person,
        IReadOnlyList<IReadOnlyDictionary<string, JsonElement>> people)
    {
        RelatedObject? Of(UxObject o)
        {
            var links = o.Fields.Where(f => f.Type == UxFieldType.User
                                            || f.Type == UxFieldType.Reference && PocSpecModel.SameName(f.Reference, obj.Name)).ToList();
            return links.Count == 0 ? null : new RelatedObject(o, links);
        }
        if (block.Objects.Count > 0)
            return block.Objects.Select(kit.Model.Object).OfType<UxObject>().Where(o => o != obj).Select(Of).OfType<RelatedObject>().ToList();
        // Tự chọn thì bỏ: tin nhắn (đối tượng của màn chat — riêng tư, không bao giờ lên trang cá nhân) và bản ghi PHỤ
        // THUỘC (tham chiếu BẮT BUỘC tới đối tượng khác: bình luận của bài, tin của hội thoại) — trang cá nhân liệt kê bài,
        // nhóm, lời mời của người đó, không liệt kê từng bình luận họ viết. Ca gốc: E2E "Bosch Connect", tab
        // "Messages · 2" và "Comments · 1" trên trang cá nhân.
        bool Private(UxObject o) => kit.Model.Blueprint.Screens.Any(s => s.Pattern == UxPattern.Chat && PocSpecModel.SameName(s.Object, o.Name))
                                    // Bản ghi GỬI TỚI một người (thông báo, lời mời kết bạn) là hộp thư của họ, không phải mục của hồ sơ.
                                    || o.Fields.Any(f => f.Type == UxFieldType.User && AddresseeWords.IsMatch(f.Name));
        bool Dependent(UxObject o) => o.Fields.Any(f => f.Type == UxFieldType.Reference && f.Required && !PocSpecModel.SameName(f.Reference, o.Name)
                                                       && !PocSpecModel.SameName(f.Reference, obj.Name));
        return kit.Model.Blueprint.Objects.Where(o => o != obj && !o.IsCatalog && !Private(o) && !Dependent(o)).Select(Of).OfType<RelatedObject>()
            .Select(r => (Related: r, Hits: people.Sum(p => Mine(kit, obj, person, p, r).Count)))
            .Where(p => p.Hits > 0)
            .OrderByDescending(p => p.Hits)
            .Take(MaxTabs)
            .Select(p => p.Related)
            .ToList();
    }

    /// <summary>Bản ghi của <paramref name="related"/> thuộc về một người: trường người mang tên họ, hoặc tham chiếu về hồ sơ của họ.</summary>
    internal static List<IReadOnlyDictionary<string, JsonElement>> Mine(PocRenderKit kit, UxObject obj, UxField? person,
        IReadOnlyDictionary<string, JsonElement> profile, RelatedObject related)
    {
        var name = NameOf(obj, person, profile);
        var id = RowId(obj, profile);
        return kit.Records(related.Object).Where(r => related.Links.Any(f =>
            f.Type == UxFieldType.User ? PocSpecModel.SameName(PocSpecModel.Raw(r, f.Name), name)
                : kit.ReferencedId(obj, PocSpecModel.Raw(r, f.Name)) == id)).ToList();
    }

    private static string Page(PocRenderKit kit, PocScreenContext ctx, UxObject obj, IReadOnlyDictionary<string, JsonElement> record, UxField? person,
        UxField? avatar, UxField? cover, UxField? status, List<string> subs, List<RelatedObject> related, List<UxAction> actions, string id, bool active)
    {
        var name = NameOf(obj, person, record);
        var rowId = RowId(obj, record);
        var state = status == null ? string.Empty : PocSpecModel.Raw(record, status.Name);
        var pageId = id + "-" + PocSpecModel.Slug(rowId);
        var sb = new StringBuilder("<article class=\"prof-page\" data-id=\"").Append(E(rowId)).Append('"');
        if (state.Length > 0)
            sb.Append(" data-state=\"").Append(E(state)).Append('"');
        sb.Append(active ? string.Empty : " hidden").Append('>');
        sb.Append("<div class=\"prof-cover gal-tone-").Append(PocGalleryBlock.Tone(name)).Append('"');
        if (cover != null && PocSpecModel.Raw(record, cover.Name) is { Length: > 0 } c)
            sb.Append(" title=\"").Append(E(c)).Append('"');
        sb.Append("><i class=\"bi bi-image\" aria-hidden=\"true\"></i></div>");
        sb.Append("<div class=\"prof-head\"><span class=\"avatar prof-avatar gal-tone-").Append(PocGalleryBlock.Tone(name)).Append('"');
        if (avatar != null && PocSpecModel.Raw(record, avatar.Name) is { Length: > 0 } a)
            sb.Append(" title=\"").Append(E(a)).Append('"');
        sb.Append(" aria-hidden=\"true\">").Append(E(Initials(name))).Append("</span><div class=\"prof-id\"><h3 class=\"prof-name\" data-poc-title>").Append(E(name)).Append("</h3>");
        var lines = SubLines(obj, record, subs);
        if (lines.Count > 0)
            sb.Append("<div class=\"prof-sub\">").Append(string.Join(" · ", lines.Select(l => E(Clip(l))))).Append("</div>");
        if (state.Length > 0)
            sb.Append("<div class=\"prof-state\" data-poc-status>").Append(Badge(state)).Append("</div>");
        sb.Append("</div>");
        if (actions.Count > 0)
            sb.Append("<div class=\"prof-actions\">").Append(kit.ActionBar(actions, ctx, small: false, state)).Append("</div>");
        sb.Append("</div>");

        // Tab: About + một tab mỗi đối tượng liên quan.
        var tabs = new List<(string Key, string Label, string Body)> { ("about", "About", About(kit, obj, record, person, avatar, cover)) };
        foreach (var r in related)
        {
            var mine = Mine(kit, obj, person, record, r);
            tabs.Add((PocSpecModel.Slug(r.Object.Name), Plural(r.Object.Name) + (mine.Count > 0 ? " · " + mine.Count : string.Empty), RelatedList(kit, r.Object, mine)));
        }
        sb.Append("<div class=\"prof-tabs\" role=\"tablist\">");
        for (var i = 0; i < tabs.Count; i++)
            sb.Append("<button type=\"button\" class=\"prof-tab").Append(i == 0 ? " is-on" : string.Empty).Append("\" role=\"tab\" aria-selected=\"").Append(i == 0 ? "true" : "false")
              .Append("\" aria-controls=\"").Append(pageId).Append('-').Append(tabs[i].Key).Append("\" data-prof-tab=\"").Append(tabs[i].Key).Append("\" data-no-toast>").Append(E(tabs[i].Label)).Append("</button>");
        sb.Append("</div>");
        for (var i = 0; i < tabs.Count; i++)
            sb.Append("<div class=\"prof-panel\" role=\"tabpanel\" id=\"").Append(pageId).Append('-').Append(tabs[i].Key).Append("\" data-prof-panel=\"").Append(tabs[i].Key).Append('"')
              .Append(i == 0 ? string.Empty : " hidden").Append('>').Append(tabs[i].Body).Append("</div>");
        return sb.Append("</article>").ToString();
    }

    private static string About(PocRenderKit kit, UxObject obj, IReadOnlyDictionary<string, JsonElement> record, UxField? person, UxField? avatar, UxField? cover)
    {
        var fields = obj.Fields.Where(f => f != person && f != avatar && f != cover && !(f.Type == UxFieldType.User && f.System && !IsCreator(f))).Select(f => f.Name);
        return "<div class=\"prof-card\">" + kit.KeyValues(obj, fields, record) + "</div>";
    }

    /// <summary>Bản ghi của người đó trong một đối tượng liên quan: dòng chính (tiêu đề hoặc đầu nội dung), trạng thái, giờ.</summary>
    private static string RelatedList(PocRenderKit kit, UxObject o, List<IReadOnlyDictionary<string, JsonElement>> mine)
    {
        if (mine.Count == 0)
            return "<div class=\"prof-card prof-none\">Nothing here yet.</div>";
        var content = PocSocial.Content(o, null);
        var title = PocSpecModel.TitleField(o);
        var status = PocSpecModel.StatusField(o);
        var when = PocGalleryBlock.PostedAt(o);
        var sb = new StringBuilder("<ul class=\"prof-card prof-items\" data-poc-entity=\"").Append(E(Entity(o))).Append("\">");
        foreach (var r in mine.Take(TabRows))
        {
            var main = title != null && PocSpecModel.Raw(r, title.Name) is { Length: > 0 } t ? t
                : content != null ? PocSpecModel.Raw(r, content.Name) : Label(o, r);
            if (main.Length > 140)
                main = main[..137].TrimEnd() + "…";
            sb.Append("<li class=\"prof-item\" data-id=\"").Append(E(RowId(o, r))).Append("\"><span class=\"prof-item-main\">").Append(E(main)).Append("</span><span class=\"prof-item-meta\">");
            if (status != null && PocSpecModel.Raw(r, status.Name) is { Length: > 0 } s)
                sb.Append(Badge(s));
            if (when != null && PocSpecModel.Raw(r, when.Name) is { Length: > 0 })
                sb.Append("<time>").Append(E(PocSocial.When(when, r))).Append("</time>");
            sb.Append("</span></li>");
        }
        if (mine.Count > TabRows)
            sb.Append("<li class=\"prof-item prof-item-more\">+").Append(mine.Count - TabRows).Append(" more</li>");
        return sb.Append("</ul>").ToString();
    }

    public override PocBlockShape Shape(PocRenderKit kit, PocBlock block, UxObject? target) =>
        target == null ? PocBlockShape.None : PocBlockShape.OfFields(block.Columns.Where(c => PocSpecModel.Field(target, c) != null).ToList());

    public override void WriteHandoff(StringBuilder sb, PocRenderedBlock block, UxObject? target)
    {
        if (target == null)
            return;
        sb.AppendLine("  - A people directory on the left (search, avatar, name, one line); the selected person's profile on the right.");
        sb.AppendLine("  - Profile header: cover image, round avatar overlapping it, name, a line of " + (block.Fields.Count > 0 ? string.Join(" · ", block.Fields) : "title · department")
                      + ", then the screen's actions (add friend, message, edit profile…) by the profile's state.");
        sb.AppendLine("  - Tabs: About (every field of the profile) and one tab per related object listing that person's records (matched by a person field carrying their name or a reference to the profile), with a count.");
        sb.AppendLine("  - On a phone the directory collapses above the profile; the header stacks (avatar centred under the cover).");
    }
}
