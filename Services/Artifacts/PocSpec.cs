using ICOGenerator.Localization;
using System.Text.RegularExpressions;

namespace ICOGenerator.Services.Artifacts;

/// <summary>
/// Deterministic reading of the AI Design Spec (markdown) into the checklist PocAudit compares the
/// generated demo against: the screen names of "Screens To Generate" and the bullets of
/// "Business Rules". The BA prompt pins the shape (one "### 6.n. Tên màn hình" heading per screen,
/// one "- BR-n: …" bullet per rule) precisely so this parser can stay a dumb scan; it is still
/// deliberately tolerant — a spec that predates that contract simply yields an empty checklist and
/// the audit skips the coverage checks instead of chasing ghosts.
/// </summary>
/// <summary>
/// Một hành động của bản thiết kế UX đọc từ "§ 6c. UX Blueprint" (dòng hệ thống chèn tất định — xem
/// <c>UxSpecSections</c>): màn nào, tác vụ nào, đặt ở đâu, nhãn gì.
/// </summary>
public sealed record PocSpecAction(string Screen, string TaskId, string Placement, string Label);

/// <summary>Dạng màn (<c>UxPattern</c>) của một màn đọc từ dòng "- Pattern: …" của "§ 6c. UX Blueprint".</summary>
public sealed record PocSpecScreenPattern(string Screen, string Pattern);

/// <summary>
/// Một NHÓM menu của bản thiết kế UX đọc từ "§ 5. Navigation Structure": nhãn nhóm + các màn hình nằm trong nó.
/// <see cref="Screens"/> chỉ gồm màn mà KHÔNG vai nào để thẳng ở menu gốc — một màn vai này gom còn vai kia để
/// phẳng thì POC (gộp mọi vai vào một menu) không thể làm đúng cả hai, nên không bắt.
/// </summary>
public sealed record PocSpecNavGroup(string Label, IReadOnlyList<string> Screens);

public sealed partial class PocSpec
{
    public static readonly PocSpec Empty = new([], [], [], [], [], [], []);

    // Defensive caps: a runaway spec must not turn the audit report into a novel.
    private const int MaxScreens = 30;
    private const int MaxRules = 40;
    private const int MaxActors = 12;
    private const int MaxActions = 200;

    public IReadOnlyList<string> Screens { get; }
    public IReadOnlyList<string> Rules { get; }

    // Vai người dùng đọc từ "§ 6b. Permission Matrix" (mỗi dòng "- PM-n (<màn hình>): <chức năng> —
    // <vai trò> (<phạm vi>)"). Đây là danh sách vai mà bản demo phải cho đổi qua lại ở khối VIEW AS
    // cuối sidebar: spec có từ hai vai mà POC không khai báo vai nào thì phân quyền chỉ nằm trên giấy.
    public IReadOnlyList<string> Roles { get; }

    // Tên các actor ở "§ 2. Target Users / Actors" (phần trước dấu ':' / ngoặc của mỗi bullet). Chỉ dùng
    // làm tập vai ĐƯỢC PHÉP thêm vào <see cref="Roles"/>: có vai spec nêu ở mục 2 nhưng không có dòng nào
    // ở 6b (vd quản trị viên của một màn spec áp dụng theo Product Brief). Không phải danh sách vai bắt buộc.
    public IReadOnlyList<string> Actors { get; }

    // Các hành động của bản thiết kế UX ("§ 6c. UX Blueprint"). Mục này do HỆ THỐNG chèn, không phải model
    // viết, nên khuôn dòng cố định và parser bám đúng khuôn đó; spec không có mục này ⇒ danh sách rỗng và
    // audit bỏ qua phép kiểm hành động.
    public IReadOnlyList<PocSpecAction> Actions { get; }

    // Dạng màn của từng màn trong "§ 6c" — cùng nguồn tất định với Actions. Audit dùng nó để kiểm bố cục có đúng
    // dạng màn bản thiết kế đã chốt không (PocAudit.CheckScreenPatterns).
    public IReadOnlyList<PocSpecScreenPattern> Patterns { get; }

    // Các nhóm menu của "§ 5. Navigation Structure" — chỉ đọc khi spec có § 6c, vì khi đó § 5 do HỆ THỐNG chèn
    // từ bản thiết kế (UxSpecSections, khuôn "- Vai «…»" + mục thụt lề); không có bản thiết kế thì § 5 là cây
    // model tự viết và không đủ tin để làm cổng. Audit giữ POC đúng các nhóm này (PocAudit.CheckNavGrouping).
    public IReadOnlyList<PocSpecNavGroup> NavGroups { get; }

    private PocSpec(
        IReadOnlyList<string> screens,
        IReadOnlyList<string> rules,
        IReadOnlyList<string> roles,
        IReadOnlyList<string> actors,
        IReadOnlyList<PocSpecAction> actions,
        IReadOnlyList<PocSpecScreenPattern> patterns,
        IReadOnlyList<PocSpecNavGroup> navGroups)
    {
        Screens = screens;
        Rules = rules;
        Roles = roles;
        Actors = actors;
        Actions = actions;
        Patterns = patterns;
        NavGroups = navGroups;
    }

    /// <summary>
    /// Nhãn <paramref name="label"/> có phải một VAI của spec không (§ 6b hoặc § 2), so khớp mờ như tên
    /// màn hình để "Nhân viên" vẫn khớp "Nhân viên (người cần tủ)". Spec không nêu vai nào ⇒ không có căn
    /// cứ để bác, trả true.
    /// </summary>
    public bool IsKnownRole(string label) =>
        (Roles.Count == 0 && Actors.Count == 0)
        // So cả tên vai đã bỏ ngoặc mô tả: VIEW AS ghi "PC" còn bảng phân quyền ghi "PC (Production Control…)",
        // và Matches chỉ cho "chứa nhau" khi tên ≥ 3 ký tự — tên vai viết tắt 2 chữ bị báo oan là không có trong spec.
        || Roles.Concat(Actors).Any(r => Matches(r, label) || Matches(WithoutDescription(r), label));

    private static string WithoutDescription(string role)
    {
        var name = role;
        while (TrailingParentheticalRegex().IsMatch(name))
            name = TrailingParentheticalRegex().Replace(name, string.Empty);
        return name.Trim();
    }

    public static PocSpec Parse(string? specMarkdown)
    {
        if (string.IsNullOrWhiteSpace(specMarkdown))
            return Empty;

        var lines = specMarkdown.Replace("\r\n", "\n").Split('\n');

        var screens = new List<string>();
        var rules = new List<string>();
        var roles = new List<string>();
        var actors = new List<string>();
        var actions = new List<PocSpecAction>();
        var patterns = new List<PocSpecScreenPattern>();
        var blueprintScreen = string.Empty;
        var navTrees = new List<List<NavTreeItem>>();
        var section = CurrentSection.Other;

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();

            var level2 = Level2HeadingRegex().Match(line);
            if (level2.Success)
            {
                section = ClassifySection(level2.Groups[1].Value);
                continue;
            }

            switch (section)
            {
                case CurrentSection.Navigation:
                    ReadNavigationLine(line, navTrees);
                    break;

                case CurrentSection.Screens:
                    var screenHeading = Level3HeadingRegex().Match(line);
                    if (screenHeading.Success)
                        AddUnique(screens, CleanScreenName(screenHeading.Groups[1].Value), MaxScreens);
                    break;

                case CurrentSection.Rules:
                    // Only TOP-LEVEL bullets/numbered items are rules — column 0, since any
                    // indentation (2+ spaces) is how markdown nests a detail under the rule above.
                    var bullet = TopLevelBulletRegex().Match(line);
                    if (bullet.Success)
                        AddUnique(rules, CleanRuleText(bullet.Groups[1].Value), MaxRules);
                    break;

                case CurrentSection.Permissions:
                    var pm = TopLevelBulletRegex().Match(line);
                    if (pm.Success)
                        AddPermissionRoles(roles, pm.Groups[1].Value);
                    break;

                case CurrentSection.Actors:
                    var actor = TopLevelBulletRegex().Match(line);
                    if (actor.Success)
                        AddActor(actors, actor.Groups[1].Value);
                    break;

                case CurrentSection.UxBlueprint:
                    var uxScreen = Level3HeadingRegex().Match(line);
                    if (uxScreen.Success)
                    {
                        blueprintScreen = uxScreen.Groups[1].Value.Trim();
                        break;
                    }
                    var uxPattern = BlueprintPatternRegex().Match(line);
                    if (uxPattern.Success && blueprintScreen.Length > 0 && patterns.Count < MaxScreens
                        && !patterns.Any(p => p.Screen == blueprintScreen))
                    {
                        patterns.Add(new PocSpecScreenPattern(blueprintScreen, uxPattern.Groups[1].Value));
                        break;
                    }
                    var uxAction = BlueprintActionRegex().Match(line);
                    if (uxAction.Success && blueprintScreen.Length > 0 && actions.Count < MaxActions)
                        actions.Add(new PocSpecAction(blueprintScreen, uxAction.Groups[1].Value,
                            uxAction.Groups[2].Value, uxAction.Groups[3].Value.Trim()));
                    break;
            }
        }

        var navGroups = patterns.Count > 0 ? NavGroupsOf(navTrees) : [];

        return screens.Count == 0 && rules.Count == 0 && roles.Count == 0 && actors.Count == 0 && actions.Count == 0
               && patterns.Count == 0
            ? Empty
            : new PocSpec(screens, rules, roles, actors, actions, patterns, navGroups);
    }

    // Một mục gốc của cây menu một vai; có Children ⇒ là nhóm.
    private sealed record NavTreeItem(string Label, List<string> Children);

    // Khuôn § 5 do UxBlueprintRenderer.RenderNavigationTree viết: "- Vai «HR» — mở đầu ở: …", rồi mục gốc thụt 2
    // dấu cách, mục con thụt 4. Dòng ngoài khuôn bị bỏ qua.
    private static void ReadNavigationLine(string line, List<List<NavTreeItem>> trees)
    {
        if (NavRoleLineRegex().IsMatch(line))
        {
            trees.Add(new List<NavTreeItem>());
            return;
        }
        if (trees.Count == 0)
            return;

        var tree = trees[^1];
        var child = NavChildLineRegex().Match(line);
        if (child.Success)
        {
            if (tree.Count > 0 && tree[^1].Children.Count < MaxScreens)
                tree[^1].Children.Add(child.Groups[1].Value.Trim());
            return;
        }
        var item = NavItemLineRegex().Match(line);
        if (item.Success && tree.Count < MaxScreens)
            tree.Add(new NavTreeItem(item.Groups[1].Value.Trim(), new List<string>()));
    }

    // Gộp nhóm cùng nhãn của mọi vai; bỏ màn mà có vai để thẳng ở menu gốc (xem PocSpecNavGroup).
    private static List<PocSpecNavGroup> NavGroupsOf(List<List<NavTreeItem>> trees)
    {
        var rootLeaves = new HashSet<string>(
            trees.SelectMany(t => t).Where(i => i.Children.Count == 0).Select(i => Key(i.Label)));

        return trees.SelectMany(t => t)
            .Where(i => i.Children.Count > 0)
            .GroupBy(i => Key(i.Label))
            .Select(g => new PocSpecNavGroup(
                g.First().Label,
                g.SelectMany(i => i.Children)
                    .Where(c => !rootLeaves.Contains(Key(c)))
                    .DistinctBy(Key)
                    .ToList()))
            .Where(g => g.Screens.Count > 0)
            .ToList();
    }

    /// <summary>
    /// Whether a spec screen name and a POC label (nav item / section data-view) refer to the same
    /// screen: equal after normalization, or one contains the other so "Màn hình Đăng nhập" still
    /// matches a section labelled "Đăng nhập". Very short labels must match exactly — containment on
    /// 1–2 characters would pair unrelated names.
    /// </summary>
    public static bool Matches(string specScreen, string pocLabel)
    {
        var a = Key(specScreen);
        var b = Key(pocLabel);
        if (a.Length == 0 || b.Length == 0)
            return false;
        if (a == b)
            return true;

        var shorter = a.Length <= b.Length ? a : b;
        return shorter.Length >= 3 && (a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal));
    }

    /// <summary>Normalization shared by both sides of the match (mirrors the shell's case-insensitive view routing).</summary>
    public static string Key(string label) =>
        WhitespaceRegex().Replace((label ?? string.Empty).Trim(), " ").ToLowerInvariant();

    private enum CurrentSection { Other, Navigation, Screens, Rules, Permissions, Actors, UxBlueprint }

    // Headings come numbered ("## 6. Screens To Generate"); classification goes by the words so a
    // renumbered spec still parses. English names are pinned by the BA prompt; the per-language
    // fallbacks (resource `Cues.Heading.*`) catch specs written in the user's language despite it.
    private static CurrentSection ClassifySection(string headingText)
    {
        var text = Key(StripNumbering(headingText));
        // "6c. UX Blueprint" TRƯỚC mọi nhánh khác: nó là bản máy đọc được của bản thiết kế, không phải một mục
        // màn hình thứ hai — để rơi vào nhánh Screens thì mỗi "### <màn>" của nó bị đếm thành một màn trùng.
        if (text.Contains("ux blueprint", StringComparison.Ordinal))
            return CurrentSection.UxBlueprint;
        // "Permission Matrix" / "phân quyền" TRƯỚC nhánh màn hình: tiêu đề § 6b hay kèm chú thích
        // "(vai trò nào làm được gì trên màn hình nào)" và chữ "màn hình" ở đó sẽ kéo nhầm sang Screens.
        if (text.Contains("permission", StringComparison.Ordinal) || HasCue(text, "Cues.Heading.Permissions"))
            return CurrentSection.Permissions;
        if (text.Contains("screen", StringComparison.Ordinal) || HasCue(text, "Cues.Heading.Screens"))
            return CurrentSection.Screens;
        if (text.Contains("business rule", StringComparison.Ordinal) || HasCue(text, "Cues.Heading.Rules"))
            return CurrentSection.Rules;
        if (text.Contains("actor", StringComparison.Ordinal) || text.Contains("target user", StringComparison.Ordinal)
            || HasCue(text, "Cues.Heading.Actors"))
            return CurrentSection.Actors;
        // "Navigation Structure" xét SAU CÙNG để không giành tiêu đề của các nhánh trên. Model đặt tiêu đề tiếng Việt
        // thì hệ thống giữ nguyên khi chèn cây menu (UxSpecSections.IsNavigationHeading), nên nhận cả "điều hướng".
        if (text.Contains("navigation", StringComparison.Ordinal) || text.Contains("điều hướng", StringComparison.Ordinal))
            return CurrentSection.Navigation;
        return CurrentSection.Other;
    }

    private static bool HasCue(string text, string key)
        => LocList.All(key).Any(cue => text.Contains(cue, StringComparison.Ordinal));

    // "### 6.1. Màn hình: Đăng nhập (/login)" → "Đăng nhập": drop the numbering, a "Screen:"-style
    // label prefix (only when followed by a separator — "Màn hình chính" must survive), a trailing
    // route/parenthetical hint, and markdown emphasis characters.
    private static string CleanScreenName(string raw)
    {
        var name = StripMarkdownEmphasis(StripNumbering(raw));
        name = ScreenLabelPrefixRegex().Replace(name, string.Empty);
        name = TrailingParentheticalRegex().Replace(name, string.Empty);
        return name.Trim();
    }

    // "PM-3 (JD Library): xem danh sách JD — HRBP, HoD (của đơn vị)" → vai "HRBP" và "HoD". Phần vai là
    // đoạn SAU dấu gạch dài cuối cùng, bỏ phạm vi trong ngoặc. Dòng không đúng khuôn (hoặc placeholder
    // "Không có") thì bỏ qua — parser này cố tình dè dặt: đoán bừa một cái tên vai còn tệ hơn không có.
    private static void AddPermissionRoles(List<string> roles, string raw)
    {
        var text = StripMarkdownEmphasis(raw).Trim();
        if (text.Length == 0 || PlaceholderBulletRegex().IsMatch(text))
            return;

        var m = PermissionActorRegex().Match(text);
        if (!m.Success)
            return;

        // Mỗi vai có thể mang phạm vi riêng: "Shift Leader (của đơn vị), Line Leader (của đơn vị), TEF Head (tất cả)".
        // Phải gỡ ngoặc TRÊN TỪNG VAI sau khi tách — gỡ một lần trên cả chuỗi chỉ ăn ngoặc cuối, sinh ra vai
        // "Shift Leader (của đơn vị)" chiếm suất của PocRole.MaxRoles và đẩy vai thật ra khỏi danh sách.
        // Tách theo dấu phân cách NGOÀI ngoặc: "PC (Production Control, Admin)" là MỘT vai.
        foreach (var actor in SplitOutsideParentheses(m.Groups[1].Value))
        {
            // Bỏ ĐÚNG MỘT ngoặc cuối (phạm vi); ngoặc mô tả đứng trước nó là một phần tên vai
            // ("Nhân viên (người cần tủ)") — IsKnownRole so cả tên không mô tả.
            var name = TrailingParentheticalRegex().Replace(StripNumbering(actor).Trim(), string.Empty)
                .Trim().Trim('.', ',', ':', ';').Trim();
            if (name.Length is > 0 and <= 40)
                AddUnique(roles, name, PocRole.MaxRoles);
        }
    }

    // Tách đoạn vai theo ActorSeparatorRegex nhưng bỏ qua dấu phân cách nằm TRONG ngoặc: che phần trong
    // ngoặc bằng ký tự trung tính cùng độ dài để vị trí khớp vẫn trỏ đúng vào chuỗi gốc.
    private static IEnumerable<string> SplitOutsideParentheses(string text)
    {
        var masked = new char[text.Length];
        var depth = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '(' or '（') depth++;
            masked[i] = depth > 0 ? '\u0001' : c;
            if (c is ')' or '）' && depth > 0) depth--;
        }

        var start = 0;
        foreach (Match sep in ActorSeparatorRegex().Matches(new string(masked)))
        {
            yield return text[start..sep.Index];
            start = sep.Index + sep.Length;
        }
        yield return text[start..];
    }

    // "**FCM** (người quản lý tủ): quản lý tủ…" → "FCM";"Owner (một người dùng duy nhất)." → "Owner".
    // Tên actor là phần trước dấu ':' (hoặc gạch dài) đầu tiên, bỏ chú thích trong ngoặc; dòng không có
    // dấu tách mà dài (một câu mô tả, không phải tên) thì bỏ — dè dặt như AddPermissionRoles.
    private static void AddActor(List<string> actors, string raw)
    {
        var text = StripMarkdownEmphasis(raw).Trim();
        if (text.Length == 0 || PlaceholderBulletRegex().IsMatch(text))
            return;

        var cut = ActorNameEndRegex().Match(text);
        var name = cut.Success ? text[..cut.Index] : text;
        name = TrailingParentheticalRegex().Replace(name.Trim().TrimEnd('.', ',', ';').Trim(), string.Empty)
            .Trim().Trim('.', ',', ':', ';').Trim();
        if (name.Length is > 0 and <= 40)
            AddUnique(actors, name, MaxActors);
    }

    private static string CleanRuleText(string raw)
    {
        var rule = StripMarkdownEmphasis(raw).Trim();
        // Placeholder bullets ("N/A", "Không có") are not rules.
        return PlaceholderBulletRegex().IsMatch(rule) ? string.Empty : rule;
    }

    private static string StripNumbering(string text) =>
        LeadingNumberingRegex().Replace(text.Trim(), string.Empty);

    private static string StripMarkdownEmphasis(string text) =>
        text.Replace("**", string.Empty).Replace("`", string.Empty).Trim();

    private static void AddUnique(List<string> list, string value, int cap)
    {
        if (value.Length == 0 || list.Count >= cap)
            return;
        if (!list.Any(x => Key(x) == Key(value)))
            list.Add(value);
    }

    // Heading "## …" (không phải "###") — dòng phân mục cấp 2 của spec markdown.
    [GeneratedRegex("^\\s{0,3}##(?!#)\\s*(.+)$")]
    private static partial Regex Level2HeadingRegex();

    // Heading "### …" — mỗi màn hình một dòng trong mục "Screens To Generate".
    [GeneratedRegex("^\\s{0,3}###\\s*(.+)$")]
    private static partial Regex Level3HeadingRegex();

    // Bullet/numbered item ở CỘT 0 (không thụt đầu dòng) — mỗi business rule một dòng.
    [GeneratedRegex("^(?:[-*+]|\\d{1,2}[.)])\\s+(.+)$")]
    private static partial Regex TopLevelBulletRegex();

    // Gộp mọi cụm khoảng trắng về một dấu cách (chuẩn hoá nhãn để so khớp).
    [GeneratedRegex("\\s+")]
    private static partial Regex WhitespaceRegex();

    // Ba biểu thức dưới đây ghép từ tiếng Anh cố định với các cụm theo từng ngôn ngữ ở resource `Cues.*`,
    // nên chúng được dựng một lần lúc chạy thay vì sinh lúc biên dịch.

    // Tiền tố nhãn "Screen:" / "Màn hình:" (chỉ khi có dấu phân cách theo sau).
    private static readonly Lazy<Regex> ScreenLabelPrefix = new(() => new Regex(
        $"^(?:screen|{LocList.Alternation("Cues.ScreenLabelPrefix")})\\s*[:\\-–—]\\s*",
        RegexOptions.IgnoreCase | RegexOptions.Compiled));

    private static Regex ScreenLabelPrefixRegex() => ScreenLabelPrefix.Value;

    // Gợi ý route/chú thích trong ngoặc ở cuối tên màn hình.
    [GeneratedRegex("\\s*[(（][^)）]*[)）]\\s*$")]
    private static partial Regex TrailingParentheticalRegex();

    // Bullet placeholder ("N/A", "none", "Không có") — không phải rule thật.
    private static readonly Lazy<Regex> PlaceholderBullet = new(() => new Regex(
        $"^(?:n/?a|none|{LocList.Alternation("Cues.EmptyBullet")})\\.?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled));

    private static Regex PlaceholderBulletRegex() => PlaceholderBullet.Value;

    // Dòng permission matrix "PM-n (…): <chức năng> — <vai trò> (<phạm vi>)" — Group1 = đoạn vai trò,
    // tức phần sau dấu gạch dài (hoặc " - ") CUỐI CÙNG của dòng.
    [GeneratedRegex("^PM[-\\s]?\\d+\\b.*(?:[—–]|\\s+-\\s+)\\s*(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex PermissionActorRegex();

    // Chỗ kết thúc tên actor trong một bullet của § 2: dấu ':' hoặc gạch dài/" - " đầu tiên.
    [GeneratedRegex("\\s*(?::|[—–]|\\s-\\s)")]
    private static partial Regex ActorNameEndRegex();

    // Nhiều vai trên cùng một dòng: "HRBP, HoD", "HRBP và HoD", "HRBP/HoD".
    private static readonly Lazy<Regex> ActorSeparator = new(() => new Regex(
        $"\\s*(?:[,;/&+]|\\b(?:and|{LocList.Alternation("Cues.And")})\\b)\\s*",
        RegexOptions.IgnoreCase | RegexOptions.Compiled));

    private static Regex ActorSeparatorRegex() => ActorSeparator.Value;

    // Dòng hành động của § 6c: "- Action T-07 | row | primary | when: Assigned | form: none | Thu hồi tủ".
    // Group1 = ID tác vụ, Group2 = vị trí, Group3 = nhãn.
    [GeneratedRegex(@"^- Action (T-\d+) \| ([a-z-]+) \| [a-z]+ \| when: .*? \| form: [a-z]+ \| (.+)$")]
    private static partial Regex BlueprintActionRegex();

    // Dòng dạng màn của § 6c: "- Pattern: library · Object: Job Description · Audience: … · Entry: nav".
    [GeneratedRegex(@"^- Pattern: ([a-z-]+)")]
    private static partial Regex BlueprintPatternRegex();

    // Các dòng § 5 (UxBlueprintRenderer.RenderNavigationTree): đầu cây của một vai, mục gốc, mục con.
    [GeneratedRegex(@"^- Vai «.+»")]
    private static partial Regex NavRoleLineRegex();

    [GeneratedRegex(@"^  - (\S.*)$")]
    private static partial Regex NavItemLineRegex();

    [GeneratedRegex(@"^    - (\S.*)$")]
    private static partial Regex NavChildLineRegex();

    // Đánh số đầu dòng ("6.", "6.1.", "1)"…) cần cắt bỏ.
    [GeneratedRegex("^\\d{1,2}(?:\\.\\d{1,2})*[.)]?\\s*")]
    private static partial Regex LeadingNumberingRegex();
}
