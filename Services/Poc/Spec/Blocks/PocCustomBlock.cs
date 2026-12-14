using System.Text;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using static ICOGenerator.Services.Poc.Spec.Blocks.PocRenderKit;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>Khối <c>custom</c> — lối thoát cuối cùng: HTML tự viết (đã lọc), có lý do; bị đếm và báo lại trong audit.</summary>
internal sealed class PocCustomBlock : PocBlockModule
{
    public override PocBlockInfo Info { get; } = new(PocBlockType.Custom, "Custom block")
    {
        FitsSide = true,
        Prompt = "`html` + `reason` (BẮT BUỘC: vì sao không khối nào ở trên diễn đạt được). Lối thoát cuối cùng: bị đếm, báo lại trong audit và người duyệt soát tay. Không script, không style tự tô, chỉ class Bootstrap/shell."
    };

    public override string Render(PocRenderKit kit, PocBlock block, UxObject? target, PocScreenContext ctx, string id)
    {
        kit.Custom.Add($"'{ctx.Screen.Name}' #{id}: {block.Reason}");
        return "<div id=\"" + id + "\" data-poc-custom=\"" + E(block.Reason) + "\">" + PocSpecHtml.Sanitize(block.Html) + "</div>\n";
    }

    public override void Validate(PocBlockCheck check)
    {
        if (check.Block.Reason.Trim().Length == 0)
            check.Errors.Add($"{check.Where}: a custom block needs a 'reason' — why no standard block fits.");
        if (check.Block.Html.Trim().Length == 0)
            check.Errors.Add($"{check.Where}: a custom block needs 'html'.");
    }

    public override void WriteHandoff(StringBuilder sb, PocRenderedBlock block, UxObject? target)
    {
        sb.Append("  - Hand-made part of the POC (not from the component catalogue): ").AppendLine(block.Source.Reason);
    }
}
