using System.Text;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using static ICOGenerator.Services.Poc.Spec.Blocks.PocRenderKit;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>Khối <c>alert</c> — ghi chú nghiệp vụ trên màn.</summary>
internal sealed class PocAlertBlock : PocBlockModule
{
    public override PocBlockInfo Info { get; } = new(PocBlockType.Alert, "Note")
    {
        FitsSide = true,
        Component = "alert",
        Prompt = "`text`, `tone`: `info|success|warning|danger`: ghi chú nghiệp vụ trên màn."
    };

    public override string Render(PocRenderKit kit, PocBlock block, UxObject? target, PocScreenContext ctx, string id)
    {
        var tone = block.Tone is "success" or "warning" or "danger" ? block.Tone : "info";
        var icon = tone switch { "success" => "check-circle", "warning" => "exclamation-triangle", "danger" => "x-octagon", _ => "info-circle" };
        return "<div class=\"alert alert-" + tone + " d-flex gap-2\" role=\"alert\"><i class=\"bi bi-" + icon + "\" aria-hidden=\"true\"></i><div>" + E(block.Text) + "</div></div>\n";
    }

    // Khối alert không có id trong HTML; khoá neo của nó đếm riêng để không xê dịch id tự đặt của các khối khác.
    public override string Key(PocBlock block, PocScreenContext ctx) =>
        block.Id.Trim().Length > 0 ? $"{ctx.Slug}-{PocSpecModel.Slug(block.Id)}" : $"{ctx.Slug}-alert-{++ctx.AlertCounter}";

    public override void Validate(PocBlockCheck check)
    {
        if (check.Block.Text.Trim().Length == 0)
            check.Errors.Add($"{check.Where}: an alert needs 'text'.");
    }

    public override void WriteHandoff(StringBuilder sb, PocRenderedBlock block, UxObject? target)
    {
        var source = block.Source;
        sb.Append("  - ").Append(source.Tone.Length > 0 ? source.Tone : "info").Append(": \"").Append(source.Text).AppendLine("\"");
    }
}
