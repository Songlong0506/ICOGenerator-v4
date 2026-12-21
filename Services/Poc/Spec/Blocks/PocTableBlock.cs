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
        Prompt = "`object`, `columns` (tên trường; trống ⇒ mặc định theo bảng trường), `filters` (trường enum/reference/user làm dropdown lọc), `pageSize` (5–100 dòng mỗi trang; trống ⇒ 10), `highlights` (tô màu ô SỐ theo ngưỡng, luật đầu khớp thắng: `[ { \"field\": \"Achievement %\", \"below\": 90, \"tone\": \"bad\" }, { \"field\": \"Achievement %\", \"below\": 100, \"tone\": \"warn\" }, { \"field\": \"Achievement %\", \"above\": 100, \"tone\": \"good\" } ]` — bảng theo dõi so với kế hoạch/định mức: sản lượng theo giờ, tỷ lệ lỗi, thời gian phản hồi). Có ô tìm kiếm, cột sắp xếp được, phân trang, số kết quả, chip bộ lọc, hành động dòng/hàng loạt theo § 6c; dòng có hơn hai nút thì chỉ nút chính nằm trên dòng, còn lại vào menu \"…\"."
    };

    public override void Validate(PocBlockCheck check)
    {
        if (check.Object == null)
            return;
        foreach (var rule in check.Block.Highlights)
        {
            var field = PocSpecModel.Field(check.Object, rule.Field);
            if (field == null || !IsNumeric(field))
                check.Errors.Add($"{check.Where}: highlight field '{rule.Field}' is not a number field of {check.Object.Name}.");
            else if (!check.Block.Columns.Contains(field.Name, StringComparer.OrdinalIgnoreCase) && check.Block.Columns.Count > 0)
                check.Warnings.Add($"{check.Where}: highlight field '{rule.Field}' is not one of the table's columns — nothing is coloured.");
            if (rule.Tone is not ("good" or "warn" or "bad"))
                check.Errors.Add($"{check.Where}: highlight tone '{rule.Tone}' must be good|warn|bad.");
            if (rule.Below == null && rule.Above == null)
                check.Errors.Add($"{check.Where}: highlight on '{rule.Field}' needs 'below' and/or 'above'.");
        }
    }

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
        if (target == null)
            return;
        WriteListHandoff(sb, block);
        foreach (var (field, rule) in Highlights(block.Source, target))
            sb.Append("  - \"").Append(field.Name).Append("\" cell is ").Append(rule.Tone).Append(" when ")
              .Append(string.Join(" and ", new[] { rule.Below is { } b ? "< " + FormatNumber(b) : null, rule.Above is { } a ? "≥ " + FormatNumber(a) : null }.OfType<string>()))
              .AppendLine(" (first matching rule wins).");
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
