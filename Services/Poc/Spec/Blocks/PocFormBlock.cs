using System.Text;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using static ICOGenerator.Services.Poc.Spec.Blocks.PocRenderKit;
using static ICOGenerator.Services.Poc.Spec.PocSpecNames;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>Khối <c>form</c> — form nhập liệu ngay trên màn: ô nhập + ràng buộc + câu báo lỗi theo bảng trường § 6e, nút gửi theo § 6c.</summary>
internal sealed class PocFormBlock : PocObjectBlockModule
{
    public override PocBlockInfo Info { get; } = new(PocBlockType.Form, "Form")
    {
        ObjectBound = true,
        Component = "form",
        Patterns = new[] { UxPattern.Form },
        Assets = new[] { "scripts/forms.js" },
        Prompt = "`object`, `fields` (trống ⇒ mọi trường nhập được, đúng ràng buộc § 6e)."
    };

    protected override string RenderObject(PocRenderKit kit, PocBlock block, UxObject obj, PocScreenContext ctx, string id)
    {
        var submit = ctx.Take(UxPlacement.DetailHeader, UxPlacement.Section)
            .Concat(ctx.Pending.Where(a => kit.IsKind(a, UxTaskKind.Create) || kit.IsKind(a, UxTaskKind.Edit)).ToList())
            .ToList();
        ctx.Pending.RemoveAll(submit.Contains);
        var sb = new StringBuilder("<div class=\"card\"><div class=\"card-body\">");
        sb.Append("<form id=\"").Append(id).Append("\" data-poc-form=\"").Append(E(Entity(obj))).Append("\" novalidate>");
        sb.Append(kit.FormFields(obj, FormFieldNames(block, obj), id));
        sb.Append("<div class=\"d-flex justify-content-end gap-2 mt-4\"><button type=\"button\" class=\"btn btn-outline-secondary\" data-poc-cancel>Cancel</button>");
        if (submit.Count == 0)
            sb.Append("<button type=\"submit\" class=\"btn btn-primary\">Save</button>");
        foreach (var action in submit)
            sb.Append(kit.SubmitButton(action));
        sb.Append("</div></form></div></div>\n");
        kit.Hooks.Add($"'{ctx.Screen.Name}': form #{id} ({obj.Name})");
        return sb.ToString();
    }

    public override PocBlockShape Shape(PocRenderKit kit, PocBlock block, UxObject? target) =>
        target == null ? PocBlockShape.None : PocBlockShape.OfFields(FormFieldNames(block, target));

    public override void WriteHandoff(StringBuilder sb, PocRenderedBlock block, UxObject? target)
    {
        if (target == null)
            return;
        sb.Append("  - Fields, in order: ").Append(string.Join(", ", block.Fields)).AppendLine(" (rules and messages in section 2).");
    }
}
