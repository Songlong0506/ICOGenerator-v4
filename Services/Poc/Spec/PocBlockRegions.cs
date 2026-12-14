using ICOGenerator.Contracts.Poc;

namespace ICOGenerator.Services.Poc.Spec;

/// <summary>Vùng thật của một khối: giá trị <see cref="PocBlock.Region"/> sạch, trống hoặc lạ ⇒ cột chính.</summary>
public static class PocBlockRegions
{
    public static string Of(PocBlock block)
    {
        var value = block.Region.Trim().ToLowerInvariant();
        return PocBlockRegion.All.Contains(value) ? value : PocBlockRegion.Main;
    }
}
