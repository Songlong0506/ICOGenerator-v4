namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>
/// Thứ khối ĐÃ DỰNG ra (cột/trường/bộ lọc/cỡ trang/nhóm sau khi áp mặc định) — đi vào <see cref="PocRenderedBlock"/>
/// cho ghi chú review và đặc tả bàn giao.
/// </summary>
internal sealed record PocBlockShape(
    IReadOnlyList<string> Fields,
    IReadOnlyList<string> Filters,
    int PageSize,
    IReadOnlyList<PocRenderedGroup> Groups)
{
    public static readonly PocBlockShape None =
        new(Array.Empty<string>(), Array.Empty<string>(), 0, Array.Empty<PocRenderedGroup>());

    public static PocBlockShape OfFields(IReadOnlyList<string> fields) => None with { Fields = fields };

    public static PocBlockShape OfGroups(IReadOnlyList<PocRenderedGroup> groups) => None with { Groups = groups };
}
