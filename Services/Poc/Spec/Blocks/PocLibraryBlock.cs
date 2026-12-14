using System.Text;
using System.Text.Json;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using static ICOGenerator.Services.Poc.Spec.Blocks.PocRenderKit;
using static ICOGenerator.Services.Poc.Spec.PocSpecNames;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>Khối <c>library</c> — thư viện CHỈ ĐỌC: cây lọc theo một trường + ô tìm + lưới thẻ.</summary>
internal sealed class PocLibraryBlock : PocObjectBlockModule
{
    public override PocBlockInfo Info { get; } = new(PocBlockType.Library, "Library")
    {
        ObjectBound = true,
        Component = "library",
        Patterns = new[] { UxPattern.Library },
        Assets = new[] { "scripts/kit-library.js", "styles/kit-library.css" },
        Prompt = "`object`, `columns`, `filters`: thư viện CHỈ ĐỌC (cây lọc + lưới thẻ)."
    };

    protected override string RenderObject(PocRenderKit kit, PocBlock block, UxObject obj, PocScreenContext ctx, string id)
    {
        var filters = ctx.Take(UxPlacement.Filter);
        var open = ctx.Take(UxPlacement.Row).FirstOrDefault();
        var search = filters.FirstOrDefault()?.Label ?? "Search " + Plural(obj.Name).ToLowerInvariant();
        var key = PocSpecModel.KeyField(obj);
        var title = PocSpecModel.TitleField(obj) ?? key;
        var meta = block.Columns.Where(c => PocSpecModel.Field(obj, c) != null).ToList();
        if (meta.Count == 0)
            meta = obj.Fields.Where(f => f != key && f != title && f.Type is UxFieldType.Text or UxFieldType.Enum or UxFieldType.Reference).Take(2).Select(f => f.Name).ToList();
        var facet = kit.FilterFields(block, obj).FirstOrDefault() is { } facetName ? PocSpecModel.Field(obj, facetName) : null;
        var records = kit.Records(obj);

        var sb = new StringBuilder("<div class=\"library\" id=\"").Append(id).Append("\" data-poc-object=\"").Append(E(obj.Name))
            .Append("\" data-poc-entity=\"").Append(E(Entity(obj))).Append('"')
            .Append(facet != null ? $" data-poc-facet=\"{E(FieldKey(facet))}\"" : string.Empty).Append('>');
        if (facet != null)
        {
            var nodes = OptionsOf(facet).Select(o => new
            {
                id = o,
                label = o,
                count = records.Count(r => PocSpecModel.SameName(PocSpecModel.Raw(r, facet.Name), o))
            });
            sb.Append("<aside class=\"lib-facets\" aria-label=\"Filter by ").Append(E(facet.Name)).Append("\"><div class=\"lib-facets-head\"><span>")
              .Append(E(facet.Name)).Append("</span></div><div class=\"facet-tree\" id=\"").Append(id).Append("-tree\" data-tree=\"")
              .Append(E(JsonSerializer.Serialize(nodes))).Append("\"></div></aside>");
        }
        sb.Append("<div class=\"lib-main\"><div class=\"lib-bar\"><div class=\"search-box\"><i class=\"bi bi-search\" aria-hidden=\"true\"></i><input class=\"form-control\" type=\"search\" data-poc-search=\"#")
          .Append(id).Append("-grid\" placeholder=\"").Append(E(search)).Append("\" aria-label=\"").Append(E(search)).Append("\"></div><span class=\"lib-count\">")
          .Append(records.Count).Append(' ').Append(E(Plural(obj.Name))).Append("</span></div><div class=\"lib-chips\"></div><div class=\"lib-grid\" id=\"").Append(id).Append("-grid\">");
        if (records.Count == 0)
            sb.Append(EmptyState("No " + Plural(obj.Name).ToLowerInvariant() + " yet", "Published items appear here."));
        foreach (var record in records)
        {
            sb.Append("<button type=\"button\" class=\"lib-card\" data-id=\"").Append(E(RowId(obj, record))).Append('"');
            if (facet != null)
                sb.Append(" data-facet=\"").Append(E(PocSpecModel.Raw(record, facet.Name))).Append('"');
            if (open != null)
                sb.Append(" data-poc-action=\"").Append(E(open.Task)).Append('"');
            sb.Append("><span class=\"lib-card-title\">").Append(E(title != null ? PocSpecModel.Raw(record, title.Name) : RowId(obj, record))).Append("</span>");
            foreach (var name in meta)
                sb.Append("<span class=\"lib-card-meta\">").Append(E(PocSpecModel.Raw(record, name))).Append("</span>");
            sb.Append("<span class=\"lib-card-foot\"><span class=\"lib-card-link\">").Append(E(open?.Label ?? "View")).Append(" <i class=\"bi bi-arrow-right\"></i></span>");
            if (key != null && key != title)
                sb.Append("<span>").Append(E(PocSpecModel.Raw(record, key.Name))).Append("</span>");
            sb.Append("</span></button>");
        }
        if (records.Count == 0 && open != null)
            sb.Append("<span class=\"visually-hidden\">").Append(E(open.Label)).Append("</span>");
        sb.Append("</div></div></div>\n");
        kit.Hooks.Add($"'{ctx.Screen.Name}': library #{id} (cards .lib-card[data-id] in #{id}-grid)");
        return sb.ToString();
    }

    public override PocBlockShape Shape(PocRenderKit kit, PocBlock block, UxObject? target) =>
        target == null ? PocBlockShape.None : PocBlockShape.OfFields(block.Columns.Where(c => PocSpecModel.Field(target, c) != null).ToList());
}
