using System.Text;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using static ICOGenerator.Services.Poc.Spec.Blocks.PocRenderKit;
using static ICOGenerator.Services.Poc.Spec.PocSpecNames;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>Khối <c>wizard</c> — nhập liệu nhiều bước; bước "Review & Submit" cuối do code tự thêm.</summary>
internal sealed class PocWizardBlock : PocObjectBlockModule
{
    public override PocBlockInfo Info { get; } = new(PocBlockType.Wizard, "Wizard")
    {
        ObjectBound = true,
        Component = "wizard",
        Patterns = new[] { UxPattern.Wizard },
        Assets = new[] { "scripts/kit-wizard.js", "styles/kit-wizard.css" },
        Prompt = "`object`, `steps`: `[ { \"title\", \"hint\", \"fields\": [ … ] } ]`; bước \"Review & Submit\" do code tự thêm."
    };

    protected override string RenderObject(PocRenderKit kit, PocBlock block, UxObject obj, PocScreenContext ctx, string id)
    {
        var finish = ctx.Pending.FirstOrDefault(a => kit.IsKind(a, UxTaskKind.Create) || kit.IsKind(a, UxTaskKind.Edit))
                     ?? ctx.Pending.FirstOrDefault(a => a.Placement is UxPlacement.DetailHeader or UxPlacement.Section);
        if (finish != null)
            ctx.Pending.Remove(finish);
        var steps = block.Steps
            .Select(s => (s.Title, s.Hint, Fields: s.Fields.Where(f => PocSpecModel.Field(obj, f) is { System: false }).ToList()))
            .Where(s => s.Fields.Count > 0)
            .ToList();
        if (steps.Count == 0)
        {
            var all = PocSpecModel.FormFields(obj).Select(f => f.Name).ToList();
            var half = (all.Count + 1) / 2;
            steps.Add(("General", "The basics of the " + obj.Name.ToLowerInvariant() + ".", all.Take(half).ToList()));
            if (all.Count > half)
                steps.Add(("Details", "The remaining information.", all.Skip(half).ToList()));
        }
        var sb = new StringBuilder("<div class=\"card\"><div class=\"card-body\"><div class=\"wizard\" id=\"").Append(id).Append("\" data-poc-object=\"").Append(E(obj.Name))
            .Append("\" data-poc-entity=\"").Append(E(Entity(obj))).Append("\">");
        sb.Append("<ol class=\"steps wizard-steps\">");
        foreach (var step in steps)
            sb.Append("<li>").Append(E(step.Title)).Append("</li>");
        sb.Append("<li>Review &amp; Submit</li></ol>");
        var index = 0;
        foreach (var step in steps)
        {
            sb.Append("<div class=\"wizard-panel\"><h3>").Append(E(step.Title)).Append("</h3>");
            if (!string.IsNullOrWhiteSpace(step.Hint))
                sb.Append("<p class=\"wizard-hint\">").Append(E(step.Hint)).Append("</p>");
            sb.Append(kit.FormFields(obj, step.Fields, $"{id}-s{++index}")).Append("</div>");
        }
        sb.Append("<div class=\"wizard-panel\"><h3>Review &amp; Submit</h3><p class=\"wizard-hint\">Check the information before you submit.</p><dl class=\"kv\" data-poc-review=\"#")
          .Append(id).Append("\"></dl></div>");
        sb.Append("<div class=\"wizard-foot\"><button type=\"button\" class=\"btn btn-outline-secondary\" data-wizard=\"back\">Back</button>")
          .Append("<button type=\"button\" class=\"btn btn-primary\" data-wizard=\"next\">Next</button>")
          .Append("<button type=\"button\" class=\"btn btn-primary\" data-wizard=\"finish\"")
          .Append(finish != null ? $" data-poc-action=\"{E(finish.Task)}\"" : string.Empty).Append('>')
          .Append(E(finish?.Label ?? "Submit")).Append("</button></div>");
        sb.Append("</div></div></div>\n");
        kit.Hooks.Add($"'{ctx.Screen.Name}': wizard #{id} (pocWizard('#{id}', {{ validate, onStep, onFinish }}))");
        return sb.ToString();
    }

    public override PocBlockShape Shape(PocRenderKit kit, PocBlock block, UxObject? target) =>
        target == null ? PocBlockShape.None : PocBlockShape.OfGroups(block.Steps.Select(g => new PocRenderedGroup(g.Title, g.Fields.Where(f => PocSpecModel.Field(target, f) != null).ToList())).ToList());

    public override void WriteHandoff(StringBuilder sb, PocRenderedBlock block, UxObject? target)
    {
        if (target == null)
            return;
        foreach (var group in block.Groups)
            sb.Append("  - Step \"").Append(group.Title).Append("\": ").AppendLine(string.Join(", ", group.Fields));
        sb.AppendLine("  - Last step: Review — every value read-only, then submit.");
    }
}
