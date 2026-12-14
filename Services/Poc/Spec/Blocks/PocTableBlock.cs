using System.Globalization;
using System.Text;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using static ICOGenerator.Services.Poc.Spec.Blocks.PocRenderKit;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>Khối <c>table</c> — bảng dữ liệu: thanh công cụ (tìm, lọc, chip bộ lọc), cột sắp xếp được, phân trang, hành động dòng/hàng loạt theo § 6c.</summary>
internal sealed class PocTableBlock : PocObjectBlockModule
{
    public override PocBlockInfo Info { get; } = new(PocBlockType.Table, "Data table")
    {
        ObjectBound = true,
        Component = "table",
        Assets = new[] { "scripts/table.js", "styles/kit-data-table.css" },
        Prompt = "`object`, `columns` (tên trường; trống ⇒ mặc định theo bảng trường), `filters` (trường enum/reference/user làm dropdown lọc), `pageSize` (5–100 dòng mỗi trang; trống ⇒ 10). Có ô tìm kiếm, cột sắp xếp được, phân trang, số kết quả, chip bộ lọc, hành động dòng/hàng loạt theo § 6c."
    };

    protected override string RenderObject(PocRenderKit kit, PocBlock block, UxObject obj, PocScreenContext ctx, string id)
    {
        var sb = new StringBuilder();
        sb.Append(kit.Toolbar(block, obj, ctx, id));
        sb.Append(kit.BulkBar(ctx, id));
        sb.Append(kit.TableMarkup(block, obj, ctx, id, compact: false));
        kit.Hooks.Add($"'{ctx.Screen.Name}': table #{id} ({obj.Name}; rows tr[data-id])");
        return sb.ToString();
    }

    public override PocBlockShape Shape(PocRenderKit kit, PocBlock block, UxObject? target) =>
        target == null ? PocBlockShape.None : new PocBlockShape(kit.Columns(block, target, compact: false), kit.FilterFields(block, target).ToList(), PageSize(block, compact: false), Array.Empty<PocRenderedGroup>());

    public override void WriteHandoff(StringBuilder sb, PocRenderedBlock block, UxObject? target)
    {
        if (target != null)
            WriteListHandoff(sb, block);
    }

    /// <summary>Phần bàn giao của danh sách dữ liệu — dùng chung với khối <c>list-detail</c>.</summary>
    internal static void WriteListHandoff(StringBuilder sb, PocRenderedBlock block)
    {
        sb.Append("  - Columns (all sortable): ").AppendLine(string.Join(", ", block.Fields));
        sb.Append("  - ").Append(block.PageSize.ToString(CultureInfo.InvariantCulture)).Append(" rows per page")
          .AppendLine(block.PageSize > 15 ? "; the table scrolls inside its frame with the header row fixed." : ".");
        sb.Append("  - Search").Append(block.Filters.Count > 0 ? " + filters: " + string.Join(", ", block.Filters) : string.Empty)
          .AppendLine("; active filters show as chips with Clear filters.");
    }
}
