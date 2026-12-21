namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>
/// DANH MỤC KHỐI — nguồn duy nhất của "bản demo có những loại khối nào". Validator, bộ dựng, prompt của agent POC
/// (<see cref="PromptReference"/>), bố cục mặc định của dạng màn và đặc tả bàn giao đều đọc từ đây.
///
/// Thêm một loại khối: viết một lớp con của <see cref="PocBlockModule"/> (hoặc <see cref="PocObjectBlockModule"/>)
/// rồi thêm nó vào <see cref="Modules"/>. Thứ tự ở đây là thứ tự khối trong prompt và trong câu báo "type không hợp lệ".
/// </summary>
internal static class PocBlockCatalog
{
    public static IReadOnlyList<PocBlockModule> Modules { get; } = new PocBlockModule[]
    {
        new PocTableBlock(),
        new PocFormBlock(),
        new PocDetailBlock(),
        new PocListDetailBlock(),
        new PocKpisBlock(),
        new PocChartBlock(),
        new PocBoardBlock(),
        new PocCalendarBlock(),
        new PocLibraryBlock(),
        new PocGalleryBlock(),
        new PocFeedBlock(),
        new PocChatBlock(),
        new PocProfileBlock(),
        new PocNotificationsBlock(),
        new PocStationBlock(),
        new PocDisplayBlock(),
        new PocWizardBlock(),
        new PocTabsBlock(),
        new PocAlertBlock(),
        new PocTreeBlock(),
        new PocTimelineBlock(),
        new PocGraphBlock(),
        new PocCompareBlock(),
        new PocWidgetBlock(),
        new PocCustomBlock()
    };

    private static readonly Dictionary<string, PocBlockModule> ByType =
        Modules.ToDictionary(m => m.Info.Type, StringComparer.Ordinal);

    /// <summary>Mọi giá trị <c>type</c> hợp lệ, theo thứ tự của danh mục.</summary>
    public static IReadOnlyList<string> Types { get; } = Modules.Select(m => m.Info.Type).ToList();

    /// <summary>Module của một loại khối (so khớp ĐÚNG chữ, như file đặc tả). <c>null</c> ⇒ loại không có.</summary>
    public static PocBlockModule? Find(string? type) =>
        type != null && ByType.TryGetValue(type, out var module) ? module : null;

    public static bool IsObjectBound(string? type) => Find(type)?.Info.ObjectBound == true;

    /// <summary>Khối làm bố cục mặc định (một khối trên đối tượng của màn) cho dạng màn này. <c>null</c> ⇒ không có.</summary>
    public static PocBlockModule? ForPattern(string? pattern) =>
        Modules.FirstOrDefault(m => m.Info.Patterns.Contains(pattern ?? string.Empty, StringComparer.Ordinal));

    /// <summary>Danh mục khối cho prompt của agent POC — mỗi loại một dòng, lấy từ <see cref="PocBlockInfo.Prompt"/>.</summary>
    public static string PromptReference() =>
        string.Join("\n", Modules.Select(m => $"  • `{m.Info.Type}` — {m.Info.Prompt}"));
}
