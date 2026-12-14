using ICOGenerator.Contracts.Requirements;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>
/// Ngữ cảnh của MỘT màn đang dựng: các hành động § 6c chưa khối nào nhận (<see cref="Pending"/> — khối nào dùng
/// hành động nào thì lấy nó ra, phần còn lại lên đầu màn) và bộ đếm của id tự đặt.
/// </summary>
internal sealed class PocScreenContext
{
    public required UxScreen Screen { get; init; }
    public required string Slug { get; init; }
    public UxObject? Object { get; init; }
    public required List<UxAction> Pending { get; init; }
    public int Counter;
    public int AlertCounter;

    public string NextId(string type) => $"{Slug}-{type}-{++Counter}";

    public List<UxAction> Take(params string[] placements)
    {
        var taken = Pending.Where(a => placements.Contains(a.Placement)).ToList();
        Pending.RemoveAll(taken.Contains);
        return taken;
    }
}
