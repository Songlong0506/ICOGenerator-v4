using ICOGenerator.Contracts.Requirements;
using static ICOGenerator.Services.Requirements.RequirementText;

namespace ICOGenerator.Services.Requirements.Ux;

/// <summary>
/// Các DẠNG MÀN một màn được phép đổi sang ở bước duyệt danh sách màn (tab "Trực quan" của Brief), và việc áp lại
/// lựa chọn của người dùng sau mỗi lượt thiết kế (<see cref="UxBlueprint.PatternChoices"/>).
///
/// <para>
/// <b>Vì sao chỉ cho đổi trong một "họ" dạng màn.</b> Dạng màn không phải chuyện thẩm mỹ: nó quyết định màn chở
/// được tác vụ nào và dữ liệu nào phải có. Một danh sách đổi được sang kanban khi đối tượng có trạng thái, sang
/// lịch khi có ngày, sang cây khi có trường cha… nhưng một form nhập không bao giờ thành một sơ đồ quan hệ. Vì thế
/// lựa chọn đưa cho người dùng là đúng các dạng mà DỮ LIỆU và TÁC VỤ của màn đó dựng được — chọn gì trong danh
/// sách ấy POC cũng dựng đúng, không phải đoán. Lọc ở đây chỉ là lớp thứ nhất; <c>ChangeScreenPatternUseCase</c>
/// còn chấm lại bằng <see cref="UxBlueprintLint"/> và từ chối nếu lựa chọn làm phát sinh lỗi thiết kế mới.
/// </para>
/// </summary>
public static class UxScreenPatterns
{
    // Họ "tập bản ghi": các cách bày MỘT tập bản ghi của một đối tượng — đổi qua lại được nếu dữ liệu cho phép.
    private static readonly string[] Collection =
    {
        UxPattern.List, UxPattern.ListDetail, UxPattern.Board, UxPattern.Calendar, UxPattern.Timeline,
        UxPattern.Tree, UxPattern.Queue, UxPattern.Graph, UxPattern.Library, UxPattern.Gallery,
        UxPattern.Feed, UxPattern.Chat, UxPattern.Profile, UxPattern.Notifications
    };

    private static readonly string[] Entry = { UxPattern.Form, UxPattern.Wizard };

    private static readonly string[] Overview = { UxPattern.Dashboard, UxPattern.Report };

    /// <summary>
    /// Các dạng <paramref name="screen"/> đổi sang được, dạng hiện tại đứng đầu. Chỉ có đúng một phần tử ⇒ màn này
    /// không có lựa chọn nào khác (trang chi tiết, danh mục gom tab, hoặc dữ liệu chỉ dựng được một dạng).
    /// </summary>
    public static IReadOnlyList<string> Options(UxBlueprint bp, UxScreen screen)
    {
        var current = UxBlueprintBuilder.NormalizePattern(screen.Pattern);
        var result = new List<string> { current };

        IEnumerable<string> family = Collection.Contains(current) ? Collection
            : Entry.Contains(current) ? Entry
            : Overview.Contains(current) ? Overview
            : Array.Empty<string>();

        foreach (var pattern in family)
        {
            if (pattern != current && Fits(bp, screen, pattern))
                result.Add(pattern);
        }
        return result;
    }

    /// <summary>Đổi được <paramref name="screen"/> sang <paramref name="pattern"/> không (dạng hiện tại luôn được).</summary>
    public static bool Allows(UxBlueprint bp, UxScreen screen, string pattern)
        => Options(bp, screen).Contains(UxBlueprintBuilder.NormalizePattern(pattern));

    // Điều kiện dữ liệu/tác vụ của từng dạng trong họ của nó.
    private static bool Fits(UxBlueprint bp, UxScreen screen, string pattern)
    {
        if (!Collection.Contains(pattern))
            return true; // form ↔ nhiều bước, tổng quan ↔ báo cáo: cùng chở một thứ, chỉ khác cách bày

        var obj = bp.Objects.FirstOrDefault(o => screen.Object.Length > 0 && Normalize(o.Name) == Normalize(screen.Object));
        if (obj == null)
            return pattern is UxPattern.List or UxPattern.ListDetail;

        var tasks = TasksOf(bp, screen);
        var readOnly = tasks.Count > 0 && tasks.All(t => UxTaskKind.ReadOnly.Contains(t.Kind));

        // Màn NHÀ duy nhất của đối tượng chỉ đổi sang dạng vẫn là màn nhà — không thì đối tượng mất chỗ để tạo,
        // sửa, và mọi trang chi tiết của nó mất chỗ mở ra.
        if (!UxPattern.Home.Contains(pattern) && IsOnlyHome(bp, screen))
            return false;
        // Ngược lại, một màn phụ (hàng chờ, sơ đồ…) không được thành màn nhà THỨ HAI của đối tượng — mỗi đối tượng
        // một nhà (luật DuplicateHome của UxBlueprintLint).
        if (UxPattern.Home.Contains(pattern) && !IsHome(screen) && HasOtherHome(bp, screen))
            return false;

        var (start, end) = UxDataShapes.Period(obj);
        var shape = UxDataShapes.Of(obj);
        return pattern switch
        {
            UxPattern.List or UxPattern.ListDetail => true,
            UxPattern.Board => obj.States.Count >= 2,
            UxPattern.Queue => obj.States.Count >= 2 && tasks.Any(t => t.Kind == UxTaskKind.Transition),
            UxPattern.Calendar => obj.IsScheduled || start != null,
            UxPattern.Timeline => start != null && (end != null || shape == UxDataShape.Timeline),
            UxPattern.Tree => shape == UxDataShape.Tree,
            UxPattern.Graph => readOnly && UxDataShapes.Links(obj).Count > 0,
            UxPattern.Library => readOnly && obj.IsDocument,
            // Thẻ đáng hơn dòng khi người ta chọn theo HÌNH hoặc theo GIÁ: đối tượng có tệp/ảnh hoặc có tiền.
            // …hoặc theo NGƯỜI: thẻ người của lời mời kết bạn / yêu cầu tham gia, thẻ nhóm có người quản lý.
            UxPattern.Gallery => obj.Fields.Any(f => f.Type is UxFieldType.File or UxFieldType.Money || f.Type == UxFieldType.User && !f.System),
            // Dòng bài: bản ghi là NỘI DUNG người dùng viết (đoạn văn) và có người đăng.
            UxPattern.Feed => obj.Fields.Any(f => f.Type == UxFieldType.LongText) && obj.Fields.Any(f => f.Type == UxFieldType.User),
            // Nhắn tin: tin có nội dung, có người gửi, có giờ gửi, và gom được thành hội thoại (tham chiếu hoặc người nhận).
            UxPattern.Chat => obj.Fields.Any(f => f.Type is UxFieldType.LongText or UxFieldType.Text)
                              && obj.Fields.Count(f => f.Type == UxFieldType.User) + obj.Fields.Count(f => f.Type == UxFieldType.Reference && !f.System) >= 2
                              && obj.Fields.Any(f => f.Type == UxFieldType.DateTime),
            // Trang cá nhân: hồ sơ của MỘT NGƯỜI — có trường người hoặc ảnh (đại diện/bìa).
            UxPattern.Profile => obj.Fields.Any(f => f.Type is UxFieldType.File || f.Type == UxFieldType.User && !f.System),
            // Hộp thông báo: bản ghi GỬI TỚI một người (trường người) có nội dung, và có cờ đã đọc hoặc giờ gửi.
            UxPattern.Notifications => obj.Fields.Any(f => f.Type == UxFieldType.User)
                                       && obj.Fields.Any(f => f.Type is UxFieldType.Text or UxFieldType.LongText)
                                       && obj.Fields.Any(f => f.Type is UxFieldType.Bool or UxFieldType.DateTime),
            _ => false
        };
    }

    private static bool IsHome(UxScreen screen)
        => UxPattern.Home.Contains(UxBlueprintBuilder.NormalizePattern(screen.Pattern));

    // Còn một màn nhà khác (kể cả danh mục gom tab) thì đối tượng vẫn có chỗ để tạo/sửa/mở chi tiết.
    private static bool IsOnlyHome(UxBlueprint bp, UxScreen screen)
        => IsHome(screen) && !HasOtherHome(bp, screen, countMasterData: true);

    // Đếm như luật DuplicateHome của UxBlueprintLint: màn danh mục gom tab không tính là "nhà" thứ hai.
    private static bool HasOtherHome(UxBlueprint bp, UxScreen screen, bool countMasterData = false)
        => bp.Screens.Any(s => s != screen
            && Normalize(s.Object) == Normalize(screen.Object)
            && UxPattern.Home.Contains(s.Pattern)
            && (countMasterData || s.Pattern != UxPattern.MasterData));

    private static List<UxTask> TasksOf(UxBlueprint bp, UxScreen screen)
        => screen.Actions
            .Select(a => bp.Tasks.FirstOrDefault(t => UxBlueprintBuilder.SameId(t.Id, a.Task)))
            .OfType<UxTask>()
            .ToList();

    /// <summary>Màn của một lựa chọn: theo ID trước, không khớp thì theo tên.</summary>
    public static UxScreen? Find(UxBlueprint bp, string? screenId, string? screenName)
        => bp.Screens.FirstOrDefault(s => !string.IsNullOrWhiteSpace(screenId) && UxBlueprintBuilder.SameId(s.Id, screenId!))
           ?? bp.Screens.FirstOrDefault(s => !string.IsNullOrWhiteSpace(screenName) && Normalize(s.Name) == Normalize(screenName));

    /// <summary>
    /// Ghi (hoặc thay) lựa chọn dạng màn của <paramref name="screen"/> vào <see cref="UxBlueprint.PatternChoices"/>
    /// và đổi dạng màn. Không kiểm tra hợp lệ — caller đã hỏi <see cref="Allows"/>.
    /// </summary>
    public static void Choose(UxBlueprint bp, UxScreen screen, string pattern, DateTime chosenAt)
    {
        pattern = UxBlueprintBuilder.NormalizePattern(pattern);
        screen.Pattern = pattern;
        bp.PatternChoices.RemoveAll(c => SameScreen(c, screen));
        bp.PatternChoices.Add(new UxPatternChoice { ScreenId = screen.Id, Screen = screen.Name, Pattern = pattern, ChosenAt = chosenAt });
    }

    /// <summary>
    /// Áp lại các lựa chọn của người dùng lên bản vừa thiết kế <paramref name="bp"/>; trả danh sách lựa chọn CÒN
    /// HIỆU LỰC để lưu tiếp. Một lựa chọn bị bỏ khi:
    /// <list type="bullet">
    ///   <item>màn của nó không còn (lượt thiết kế đã gộp/bỏ màn đó);</item>
    ///   <item>dạng đã chọn không còn dựng được với dữ liệu/tác vụ hiện tại (<see cref="Allows"/>) — ví dụ đối tượng
    ///   không còn trạng thái thì không còn kanban;</item>
    ///   <item>người dùng gửi một góp ý thiết kế về đúng màn đó SAU lúc chọn — lời mới hơn thắng, dạng màn để lượt
    ///   thiết kế quyết theo góp ý.</item>
    /// </list>
    /// </summary>
    public static List<UxPatternChoice> ApplyChoices(UxBlueprint bp, IReadOnlyList<UxPatternChoice>? choices, IReadOnlyList<UxDesignNote>? notes)
    {
        var kept = new List<UxPatternChoice>();
        foreach (var choice in (choices ?? Array.Empty<UxPatternChoice>()).OrderBy(c => c.ChosenAt))
        {
            var screen = Find(bp, choice.ScreenId, choice.Screen);
            if (screen == null || Superseded(choice, notes) || !Allows(bp, screen, choice.Pattern))
                continue;
            screen.Pattern = UxBlueprintBuilder.NormalizePattern(choice.Pattern);
            kept.RemoveAll(c => SameScreen(c, screen));
            kept.Add(new UxPatternChoice { ScreenId = screen.Id, Screen = screen.Name, Pattern = screen.Pattern, ChosenAt = choice.ChosenAt });
        }
        return kept;
    }

    private static bool Superseded(UxPatternChoice choice, IReadOnlyList<UxDesignNote>? notes)
        => (notes ?? Array.Empty<UxDesignNote>()).Any(n => n.CreatedAt > choice.ChosenAt
            && choice.Screen.Length > 0
            && (Normalize(n.Screen) == Normalize(choice.Screen)
                || n.Text.Contains(choice.Screen, StringComparison.OrdinalIgnoreCase)));

    private static bool SameScreen(UxPatternChoice choice, UxScreen screen)
        => (choice.ScreenId.Length > 0 && UxBlueprintBuilder.SameId(choice.ScreenId, screen.Id))
           || (choice.Screen.Length > 0 && Normalize(choice.Screen) == Normalize(screen.Name));
}
