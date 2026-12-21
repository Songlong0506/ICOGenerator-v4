using System.Text.RegularExpressions;
using ICOGenerator.Contracts.Requirements;

namespace ICOGenerator.Services.Poc.Spec;

/// <summary>
/// Menu trái của bản demo dựng từ điều hướng THEO VAI của bản thiết kế (§ 5): gộp cây của các vai thành một cây,
/// mục nào chỉ một số vai thấy thì mang <c>roles</c> để khối VIEW AS ẩn/hiện. Model không còn tự đặt menu — menu
/// của demo luôn đúng menu của thiết kế.
/// </summary>
public static class PocSpecNavigation
{
    private const string GroupIcon = "folder2";

    public static List<PocNavItem> Build(PocSpecModel model)
    {
        var roles = model.Roles();
        var result = new List<PocNavItem>();
        var leafRoles = new Dictionary<PocNavItem, List<string>>();

        foreach (var nav in model.Blueprint.Navigation)
        {
            foreach (var item in nav.Items)
            {
                if (item.Children.Count > 0)
                {
                    var group = result.FirstOrDefault(r => r.Children != null && PocSpecModel.SameName(r.Label, item.Label));
                    if (group == null)
                    {
                        group = new PocNavItem { Label = Label(item), Icon = GroupIcon, Children = new List<PocNavItem>() };
                        result.Add(group);
                    }
                    foreach (var child in item.Children)
                        AddLeaf(model, group.Children!, child, nav.Role, leafRoles);
                }
                else
                {
                    AddLeaf(model, result, item, nav.Role, leafRoles);
                }
            }
        }

        // Chưa có điều hướng (bản thiết kế cũ): mọi màn vào từ menu, theo thứ tự màn hình.
        if (result.Count == 0)
            foreach (var screen in model.Blueprint.Screens.Where(s => s.Entry == UxEntry.Nav))
                result.Add(new PocNavItem { Label = screen.Name, Icon = IconFor(screen.Pattern) });

        foreach (var (leaf, seen) in leafRoles)
        {
            var distinct = seen.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (roles.Count >= 2 && distinct.Count < roles.Count && !distinct.Any(BaseRole.Is))
                leaf.Roles = roles.Where(r => distinct.Contains(r, StringComparer.OrdinalIgnoreCase)).ToList();
        }
        foreach (var group in result.Where(r => r.Children != null))
        {
            var childRoles = group.Children!.Select(c => c.Roles).ToList();
            if (childRoles.All(r => r != null))
                group.Roles = childRoles.SelectMany(r => r!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        result.RemoveAll(r => r.Children is { Count: 0 });
        return result;
    }

    public static string FirstLeaf(IReadOnlyList<PocNavItem> items)
    {
        foreach (var item in items)
        {
            if (item.Children is { Count: > 0 })
                return item.Children[0].Label;
            return item.Label;
        }
        return string.Empty;
    }

    /// <summary>
    /// Icon của một mục menu: dạng màn danh sách chung chung (list, queue, list-detail, board) mà TÊN màn nói rõ nó là
    /// gì (Friend Requests, Groups, Moderation Queue…) thì lấy icon theo tên — ca gốc: E2E "Bosch Connect", bốn mục
    /// menu cùng một icon danh sách. Còn lại theo dạng màn (<see cref="IconFor(string)"/>).
    /// </summary>
    public static string IconFor(UxScreen screen)
    {
        if (screen.Pattern is UxPattern.List or UxPattern.Queue or UxPattern.ListDetail or UxPattern.Board or UxPattern.Gallery)
            foreach (var (words, icon) in NamedIcons)
                if (words.IsMatch(screen.Name))
                    return icon;
        return IconFor(screen.Pattern);
    }

    private static readonly (Regex Words, string Icon)[] NamedIcons =
        new (string Pattern, string Icon)[]
        {
            (@"\b(friend|connection|follow)", "person-plus"),
            (@"\b(group|community|club|team)", "people"),
            (@"\b(message|chat|inbox|conversation)", "chat-dots"),
            (@"\b(notification|alert|reminder)", "bell"),
            (@"\b(moderation|violation|abuse)", "shield-check"),
            (@"\b(appeal|complaint|dispute)", "flag"),
            (@"\b(event|meeting|booking)", "calendar-event"),
            (@"\b(post|news|announcement|article)", "newspaper"),
            (@"\b(member|employee|people|directory|staff)", "person-badge"),
            (@"\b(order|purchase|invoice)", "receipt"),
            (@"\b(ticket|incident)", "ticket-perforated")
        }.Select(p => (new Regex(p.Pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), p.Icon)).ToArray();

    public static string IconFor(string pattern) => pattern switch
    {
        UxPattern.Dashboard => "speedometer2",
        UxPattern.List => "list-ul",
        UxPattern.Queue => "inbox",
        UxPattern.Calendar => "calendar3",
        UxPattern.Board => "kanban",
        UxPattern.Library => "journal-text",
        UxPattern.Gallery => "grid-3x3-gap",
        UxPattern.Feed => "house-door",
        UxPattern.Chat => "chat-dots",
        UxPattern.Profile => "person-circle",
        UxPattern.Notifications => "bell",
        UxPattern.Tree => "diagram-3",
        UxPattern.Timeline => "bar-chart-steps",
        UxPattern.Graph => "share",
        UxPattern.MasterData => "sliders",
        UxPattern.Report => "bar-chart",
        UxPattern.Form or UxPattern.Wizard => "pencil-square",
        UxPattern.ListDetail => "layout-split",
        UxPattern.Detail => "file-text",
        UxPattern.Station => "tablet-landscape",
        UxPattern.Display => "display",
        _ => "circle"
    };

    private static void AddLeaf(PocSpecModel model, List<PocNavItem> into, UxNavItem item, string role, Dictionary<PocNavItem, List<string>> leafRoles)
    {
        var screen = model.Screen(item.Screen) ?? model.Screen(item.Label);
        if (screen == null)
            return; // mục trỏ vào màn không có: lint của thiết kế đã báo, demo không vẽ mục chết
        var leaf = into.FirstOrDefault(l => PocSpecModel.SameName(l.Label, screen.Name));
        if (leaf == null)
        {
            leaf = new PocNavItem { Label = screen.Name, Icon = IconFor(screen) };
            into.Add(leaf);
            leafRoles[leaf] = new List<string>();
        }
        if (!string.IsNullOrWhiteSpace(role))
            leafRoles[leaf].Add(role.Trim());
    }

    private static string Label(UxNavItem item) => string.IsNullOrWhiteSpace(item.Label) ? "Menu" : item.Label.Trim();
}
