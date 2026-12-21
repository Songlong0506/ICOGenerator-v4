using System.Text.Json;
using System.Text.RegularExpressions;
using ICOGenerator.Contracts.Requirements;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>
/// Cách ba khối mạng xã hội (<c>feed</c>, <c>chat</c>, <c>profile</c>) đọc một bản thiết kế không hề biết chữ "bài
/// đăng" hay "tin nhắn": trường nào là NỘI DUNG, ai là NGƯỜI ĐĂNG, lúc nào đăng, ai được xem, ảnh, bài được chia sẻ;
/// đối tượng nào là BÌNH LUẬN / CẢM XÚC của một bài (đối tượng con trỏ về nó), hành động nào là Thích / Bình luận /
/// Chia sẻ. Gom về một chỗ để khối, runtime (qua spec JSON trên khối) và đặc tả bàn giao hiểu giống nhau.
///
/// <para>
/// Mọi nhận diện theo KIỂU trường trước, TÊN trường sau (mô hình dữ liệu đặt tên tiếng Anh Title Case, đôi khi
/// tiếng Việt) — vì không có lượt nào gắn nhãn "đây là nội dung bài". Không nhận ra thì khối vẫn dựng (lùi về tiêu
/// đề của bản ghi), chỉ thiếu phần trình bày đó.
/// </para>
/// </summary>
internal static class PocSocial
{
    /// <summary>Sáu cảm xúc của nút Thích, theo thứ tự quen của mạng xã hội. Tên là nhãn giao diện (tiếng Anh).</summary>
    internal static readonly (string Name, string Emoji)[] Reactions =
    {
        ("Like", "👍"), ("Love", "❤️"), ("Haha", "😆"), ("Wow", "😮"), ("Sad", "😢"), ("Angry", "😡")
    };

    private static readonly Regex LikeWords = new(@"\b(like|likes|react|reaction|reactions|thích|cảm xúc|bày tỏ)\b", Opts);
    private static readonly Regex CommentWords = new(@"\b(comment|comments|reply|replies|bình luận|trả lời)\b", Opts);
    private static readonly Regex ShareWords = new(@"\b(share|shares|repost|reshare|chia sẻ)\b", Opts);
    private static readonly Regex AudienceWords = new(@"(visib|audience|privacy|who can see|quyền xem|đối tượng xem|phạm vi)", Opts);
    private static readonly Regex SharedWords = new(@"(shar|repost|original|quote|chia sẻ|bài gốc)", Opts);
    private static readonly Regex PinnedWords = new(@"\b(pinned|official|featured|ghim|chính thức)\b", Opts);
    private static readonly Regex StoryWords = new(@"\b(story|stories|tin 24h)\b", Opts);
    private static readonly Regex ReactionTypeWords = new(@"(reaction|emotion|feeling|cảm xúc|loại)", Opts);
    private const RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary>Một hành động trên thẻ bài đóng vai nào của thanh Thích / Bình luận / Chia sẻ.</summary>
    internal enum Role { Other, Like, Comment, Share }

    /// <summary>
    /// Vai của một hành động theo NHÃN rồi tên tác vụ. Thứ tự hỏi: bình luận trước chia sẻ trước thích — "Reply to
    /// comment" là bình luận, "Share post" là chia sẻ, "Like comment" vẫn là thích.
    /// </summary>
    internal static Role RoleOf(UxAction action, UxTask? task)
    {
        var text = action.Label + " " + (task?.Name ?? string.Empty);
        if (LikeWords.IsMatch(action.Label))
            return Role.Like;
        if (CommentWords.IsMatch(text))
            return Role.Comment;
        if (ShareWords.IsMatch(text))
            return Role.Share;
        return LikeWords.IsMatch(text) ? Role.Like : Role.Other;
    }

    /// <summary>Trường NỘI DUNG: trường khối khai báo, không thì đoạn văn đầu tiên người dùng nhập, rồi tiêu đề.</summary>
    internal static UxField? Content(UxObject obj, string? declared) =>
        (string.IsNullOrWhiteSpace(declared) ? null : PocSpecModel.Field(obj, declared))
        ?? obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.LongText && !f.System)
        ?? obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.LongText)
        ?? PocSpecModel.TitleField(obj);

    /// <summary>NGƯỜI ĐĂNG / người gửi: trường người là người tạo (Created By, Posted By, Sender…), không thì trường người đầu tiên.</summary>
    internal static UxField? Author(UxObject obj) =>
        obj.Fields.FirstOrDefault(PocRenderKit.IsCreator)
        ?? obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.User && Regex.IsMatch(f.Name, @"\b(sender|from|người gửi|người đăng)\b", Opts))
        ?? obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.User);

    /// <summary>Trường "ai được xem" (Visibility, Audience, Privacy…) — một lựa chọn.</summary>
    internal static UxField? Audience(UxObject obj) =>
        obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.Enum && AudienceWords.IsMatch(f.Name));

    /// <summary>Ảnh / tệp đính kèm của bài (trường tệp đầu tiên).</summary>
    internal static UxField? Media(UxObject obj) => obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.File);

    /// <summary>Bài được CHIA SẺ lại: trường tham chiếu về chính đối tượng mà tên nói chuyện chia sẻ (Shared Post, Original Post…).</summary>
    internal static UxField? Shared(UxObject obj) =>
        obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.Reference && PocSpecModel.SameName(f.Reference, obj.Name) && SharedWords.IsMatch(f.Name));

    /// <summary>Cờ ghim / tin chính thức (bool) — thẻ mang nhãn và đứng đầu dòng.</summary>
    internal static UxField? Pinned(UxObject obj) =>
        obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.Bool && PinnedWords.IsMatch(f.Name));

    /// <summary>Chữ của chip cờ ghim trên thẻ: "Official" cho cờ tin chính thức, còn lại "Pinned" — không chép tên trường ("Official News Label").</summary>
    internal static string PinLabel(UxField pinned) =>
        Regex.IsMatch(pinned.Name, @"(official|chính thức)", Opts) ? "Official" : "Pinned";

    /// <summary>Trường tham chiếu về bản ghi CHA cùng loại (trả lời của một bình luận) — không phải bài chia sẻ.</summary>
    internal static UxField? Parent(UxObject obj) =>
        obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.Reference && PocSpecModel.SameName(f.Reference, obj.Name) && !SharedWords.IsMatch(f.Name));

    /// <summary>Các đối tượng con trỏ về <paramref name="obj"/> bằng một trường tham chiếu người dùng nhập.</summary>
    internal static IEnumerable<(UxObject Child, UxField Link)> Children(PocSpecModel model, UxObject obj) =>
        model.Blueprint.Objects
            .Where(o => o != obj)
            .Select(o => (Child: o, Link: o.Fields.FirstOrDefault(f => f.Type == UxFieldType.Reference && PocSpecModel.SameName(f.Reference, obj.Name))))
            .Where(p => p.Link != null)
            .Select(p => (p.Child, p.Link!));

    /// <summary>
    /// Đối tượng BÌNH LUẬN của bài: con trỏ về bài, có đoạn văn và không phải cảm xúc; ưu tiên đối tượng khối khai
    /// trong <c>objects</c>, rồi tên có chữ comment/bình luận.
    /// </summary>
    internal static (UxObject Child, UxField Link)? Comments(PocSpecModel model, UxObject obj, IReadOnlyList<string> declared)
    {
        var candidates = Children(model, obj)
            .Where(c => c.Child.Fields.Any(f => f.Type == UxFieldType.LongText) && ReactionType(c.Child) == null).ToList();
        foreach (var c in candidates)
            if (declared.Any(d => PocSpecModel.SameName(d, c.Child.Name)))
                return c;
        foreach (var c in candidates)
            if (CommentWords.IsMatch(c.Child.Name))
                return c;
        return candidates.Count > 0 ? candidates[0] : null;
    }

    /// <summary>Đối tượng CẢM XÚC của bài: con trỏ về bài, có một lựa chọn là loại cảm xúc (Like / Love…).</summary>
    internal static (UxObject Child, UxField Link, UxField Type)? ReactionsOf(PocSpecModel model, UxObject obj)
    {
        foreach (var (child, link) in Children(model, obj))
            if (ReactionType(child) is { } type)
                return (child, link, type);
        return null;
    }

    private static UxField? ReactionType(UxObject obj) =>
        obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.Enum
            && (f.Options.Count(o => Reactions.Any(r => PocSpecModel.SameName(r.Name, o)) || PocSpecModel.SameName(o, "Thích")) >= 2
                || ReactionTypeWords.IsMatch(f.Name) && Regex.IsMatch(obj.Name, @"(reaction|like|cảm xúc)", Opts)));

    /// <summary>Đối tượng STORY (tin 24 giờ) cho dải trên cùng của dòng bài: khối khai trong <c>objects</c>, không thì theo tên.</summary>
    internal static UxObject? Story(PocSpecModel model, UxObject feed, IReadOnlyList<string> declared) =>
        declared.Select(model.Object).OfType<UxObject>().FirstOrDefault(o => o != feed && StoryWords.IsMatch(o.Name))
        ?? model.Blueprint.Objects.FirstOrDefault(o => o != feed && StoryWords.IsMatch(o.Name));

    /// <summary>Icon Bootstrap của một giá trị "ai được xem" — quả địa cầu, bạn bè, khoá, nhóm.</summary>
    internal static string AudienceIcon(string value)
    {
        var v = value.ToLowerInvariant();
        if (Regex.IsMatch(v, @"(only me|chỉ mình|private|riêng tư)"))
            return "lock-fill";
        if (Regex.IsMatch(v, @"(friend|bạn bè)"))
            return "people-fill";
        if (Regex.IsMatch(v, @"(group|nhóm|team|department|phòng)"))
            return "people";
        return "globe2";
    }

    /// <summary>
    /// Thứ tự của dòng bài: bài ghim trước, rồi mới nhất trước (theo giờ đăng), giữ thứ tự dữ liệu khi bằng nhau — mạng xã
    /// hội nào cũng đọc từ trên xuống bài mới. Không có giờ đăng thì giữ nguyên thứ tự của dữ liệu mẫu.
    /// </summary>
    internal static List<IReadOnlyDictionary<string, JsonElement>> Newest(
        IReadOnlyList<IReadOnlyDictionary<string, JsonElement>> records, UxField? posted, UxField? pinned)
    {
        return records.Select((r, i) => (Record: r, Index: i))
            .OrderByDescending(p => pinned != null && IsOn(PocSpecModel.Raw(p.Record, pinned.Name)))
            .ThenByDescending(p => posted == null ? string.Empty : PocSpecModel.Raw(p.Record, posted.Name), StringComparer.Ordinal)
            .ThenBy(p => p.Index)
            .Select(p => p.Record)
            .ToList();
    }

    internal static bool IsOn(string raw) => raw is "true" or "True" or "1" or "yes" or "Yes";

    /// <summary>Giờ đăng như thẻ hiện khi chưa có runtime: <c>yyyy-MM-dd HH:mm</c> (runtime đổi sang "2 h", "3 d").</summary>
    internal static string When(UxField? posted, IReadOnlyDictionary<string, JsonElement> record) =>
        posted == null ? string.Empty : PocSpecModel.Display(posted, PocSpecModel.Raw(record, posted.Name));

    /// <summary>
    /// "TÔI" của bản demo nhắn tin: người gửi xuất hiện nhiều nhất trong dữ liệu mẫu — trong hộp thư của một người,
    /// người đó có mặt ở mọi hội thoại. Bằng nhau thì người xuất hiện trước. Rỗng ⇒ không có trường người gửi.
    /// </summary>
    internal static string Me(IEnumerable<IReadOnlyDictionary<string, JsonElement>> records, UxField? sender)
    {
        if (sender == null)
            return string.Empty;
        return records.Select(r => PocSpecModel.Raw(r, sender.Name)).Where(v => v.Length > 0)
            .Select((v, i) => (Value: v, Index: i))
            .GroupBy(p => p.Value, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Min(p => p.Index))
            .Select(g => g.Key).FirstOrDefault() ?? string.Empty;
    }
}
