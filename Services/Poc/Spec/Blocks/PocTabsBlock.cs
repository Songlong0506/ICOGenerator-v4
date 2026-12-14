using System.Text;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using static ICOGenerator.Services.Poc.Spec.Blocks.PocRenderKit;
using static ICOGenerator.Services.Poc.Spec.PocSpecNames;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>Khối <c>tabs</c> — danh mục gom tab (master data): mỗi danh mục một tab CRUD.</summary>
internal sealed class PocTabsBlock : PocBlockModule
{
    public override PocBlockInfo Info { get; } = new(PocBlockType.Tabs, "Catalog tabs")
    {
        Component = "tabs",
        HandoffNamesObject = false,
        Assets = new[] { "scripts/crud.js", "styles/kit-master-queue.css" },
        Prompt = "`objects`: các danh mục, mỗi danh mục một tab CRUD (Active/Inactive thay cho xoá)."
    };

    public override string Render(PocRenderKit kit, PocBlock block, UxObject? target, PocScreenContext ctx, string id)
    {
        var objects = block.Objects.Select(kit.Model.Object).OfType<UxObject>().ToList();
        if (objects.Count == 0 && ctx.Object != null)
            objects.Add(ctx.Object);
        var sb = new StringBuilder("<ul class=\"nav nav-tabs\" role=\"tablist\" id=\"").Append(id).Append("\">");
        for (var i = 0; i < objects.Count; i++)
        {
            var pane = id + "-" + PocSpecModel.Slug(objects[i].Name);
            sb.Append("<li class=\"nav-item\" role=\"presentation\"><button class=\"nav-link").Append(i == 0 ? " active" : string.Empty)
              .Append("\" data-bs-toggle=\"tab\" data-bs-target=\"#").Append(pane).Append("\" type=\"button\" role=\"tab\" data-no-toast>")
              .Append(E(objects[i].Name)).Append(" <span class=\"badge\" data-crud-count=\"").Append(E(Entity(objects[i]))).Append("\">")
              .Append(kit.Records(objects[i]).Count).Append("</span></button></li>");
        }
        sb.Append("</ul><div class=\"tab-content\">");
        for (var i = 0; i < objects.Count; i++)
        {
            var obj = objects[i];
            var pane = id + "-" + PocSpecModel.Slug(obj.Name);
            kit.EnsureModal(obj);
            var create = ctx.Pending.FirstOrDefault(a => kit.IsKind(a, UxTaskKind.Create) && PocSpecModel.SameName(kit.Model.Task(a.Task)?.Object, obj.Name));
            if (create != null)
                ctx.Pending.Remove(create);
            sb.Append("<div class=\"tab-pane fade").Append(i == 0 ? " show active" : string.Empty).Append("\" id=\"").Append(pane).Append("\" role=\"tabpanel\">");
            var search = "Search " + Plural(obj.Name).ToLowerInvariant();
            sb.Append("<div class=\"toolbar\"><div class=\"search-box\"><i class=\"bi bi-search\" aria-hidden=\"true\"></i><input class=\"form-control\" type=\"search\" data-crud-search=\"")
              .Append(E(Entity(obj))).Append("\" placeholder=\"").Append(E(search)).Append("\" aria-label=\"").Append(E(search)).Append("\"></div><div class=\"toolbar-end\">")
              .Append("<button type=\"button\" class=\"btn btn-primary\" data-crud-add=\"").Append(E(Entity(obj))).Append("\" data-bs-toggle=\"modal\" data-bs-target=\"#")
              .Append(ModalId(obj)).Append('"').Append(create != null ? $" data-poc-action=\"{E(create.Task)}\"" : string.Empty).Append("><i class=\"bi bi-plus-lg me-1\"></i>")
              .Append(E(create?.Label ?? "Add " + obj.Name)).Append("</button></div></div>");
            var tableBlock = new PocBlock { Type = PocBlockType.Table, Object = obj.Name };
            var rowActions = ctx.Pending.Where(a => a.Placement == UxPlacement.Row && PocSpecModel.SameName(kit.Model.Task(a.Task)?.Object, obj.Name)).ToList();
            var others = ctx.Pending.Where(a => a.Placement == UxPlacement.Row && !rowActions.Contains(a)).ToList();
            ctx.Pending.RemoveAll(others.Contains);
            sb.Append(kit.TableMarkup(tableBlock, obj, ctx, pane + "-table", compact: false));
            ctx.Pending.AddRange(others);
            sb.Append("</div>");
        }
        sb.Append("</div>\n");
        return sb.ToString();
    }

    public override void Validate(PocBlockCheck check)
    {
        foreach (var name in check.Block.Objects.Where(n => check.Model.Object(n) == null))
            check.Errors.Add($"{check.Where}: tab object '{name}' is not in the design.");
    }

    public override void WriteHandoff(StringBuilder sb, PocRenderedBlock block, UxObject? target)
    {
        var source = block.Source;
        sb.Append("  - One tab per catalog: ").Append(string.Join(", ", source.Objects.Count > 0 ? source.Objects : new List<string> { block.Object }))
          .AppendLine("; each tab is a table with Add, Edit and Delete.");
    }
}
