using System.Reflection;
using System.Text.Json;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Poc.Handoff;
using ICOGenerator.Services.Poc.Spec;
using ICOGenerator.Services.Poc.Spec.Blocks;
using ICOGenerator.Services.Prompts;
using ICOGenerator.Services.Workflows;
using ICOGenerator.Tests.Artifacts;
using Xunit;

namespace ICOGenerator.Tests.Poc;

/// <summary>
/// Hợp đồng của danh mục khối: mỗi loại khối là MỘT module và mọi nơi khác (hằng của Contracts, prompt của agent POC,
/// bảng ánh xạ thành phần, manifest của shell, bộ dựng, đặc tả bàn giao) nhận module đó mà không phải sửa tay.
/// Thêm một module mà quên một trong các chỗ đó thì test ở đây đỏ.
/// </summary>
public sealed class PocBlockCatalogTests
{
    // Một khối mẫu cho MỖI loại — dựng trên bản thiết kế mẫu của PocScreenSpecTests. Thêm module mới thì thêm mẫu ở đây.
    private static readonly Dictionary<string, string> Samples = new(StringComparer.Ordinal)
    {
        [PocBlockType.Table] = """{ "type": "table", "id": "s", "object": "Leave Request", "filters": ["Leave Type"] }""",
        [PocBlockType.Form] = """{ "type": "form", "id": "s", "object": "Leave Request" }""",
        [PocBlockType.Detail] = """{ "type": "detail", "id": "s", "object": "Leave Request" }""",
        [PocBlockType.ListDetail] = """{ "type": "list-detail", "id": "s", "object": "Leave Request" }""",
        [PocBlockType.Kpis] = """{ "type": "kpis", "id": "s", "items": [ { "label": "Pending", "object": "Leave Request", "where": { "Status": "Submitted" } } ] }""",
        [PocBlockType.Chart] = """{ "type": "chart", "id": "s", "object": "Leave Request", "groupBy": "Status" }""",
        [PocBlockType.Board] = """{ "type": "board", "id": "s", "object": "Leave Request" }""",
        [PocBlockType.Calendar] = """{ "type": "calendar", "id": "s", "object": "Leave Request" }""",
        [PocBlockType.Library] = """{ "type": "library", "id": "s", "object": "Leave Request" }""",
        [PocBlockType.Gallery] = """{ "type": "gallery", "id": "s", "object": "Leave Request", "field": "Days", "filters": ["Leave Type"] }""",
        [PocBlockType.Feed] = """{ "type": "feed", "id": "s", "object": "Leave Request" }""",
        [PocBlockType.Chat] = """{ "type": "chat", "id": "s", "object": "Leave Request" }""",
        [PocBlockType.Profile] = """{ "type": "profile", "id": "s", "object": "Leave Request", "columns": ["Leave Type"] }""",
        [PocBlockType.Notifications] = """{ "type": "notifications", "id": "s", "object": "Leave Request" }""",
        [PocBlockType.Station] = """{ "type": "station", "id": "s", "object": "Leave Request", "fields": ["Days"] }""",
        [PocBlockType.Display] = """{ "type": "display", "id": "s", "object": "Leave Request", "groupBy": "Leave Type" }""",
        [PocBlockType.Wizard] = """{ "type": "wizard", "id": "s", "object": "Leave Request" }""",
        [PocBlockType.Tabs] = """{ "type": "tabs", "id": "s", "objects": ["Leave Type"] }""",
        [PocBlockType.Alert] = """{ "type": "alert", "id": "s", "text": "Requests close on Friday." }""",
        [PocBlockType.Tree] = """{ "type": "tree", "id": "s", "object": "Leave Type" }""",
        [PocBlockType.Timeline] = """{ "type": "timeline", "id": "s", "object": "Leave Request", "groupBy": "Leave Type" }""",
        [PocBlockType.Graph] = """{ "type": "graph", "id": "s", "object": "Leave Request" }""",
        [PocBlockType.Compare] = """{ "type": "compare", "id": "s", "object": "Leave Request", "fields": ["Leave Type", "Days", "Status"] }""",
        [PocBlockType.Widget] = """{ "type": "widget", "id": "s", "object": "Leave Request", "script": "api.empty('Nothing to draw.');", "reason": "No block draws a floor plan." }""",
        [PocBlockType.Custom] = """{ "type": "custom", "id": "s", "html": "<div class=\"card\">Map</div>", "reason": "No block draws a floor plan." }"""
    };

    [Fact]
    public void Catalog_HasOneModulePerType_AndEveryContractConstant()
    {
        Assert.Equal(PocBlockCatalog.Types.Count, PocBlockCatalog.Types.Distinct(StringComparer.Ordinal).Count());
        var constants = typeof(PocBlockType).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToList();
        Assert.Equal(constants.OrderBy(c => c, StringComparer.Ordinal), PocBlockCatalog.Types.OrderBy(c => c, StringComparer.Ordinal));
        foreach (var type in PocBlockCatalog.Types)
        {
            var module = PocBlockCatalog.Find(type)!;
            Assert.False(string.IsNullOrWhiteSpace(module.Info.Title));
            Assert.False(string.IsNullOrWhiteSpace(module.Info.Prompt));
        }
        Assert.Null(PocBlockCatalog.Find("Table")); // so khớp đúng chữ, như file đặc tả
    }

    [Fact]
    public void Patterns_MapToAtMostOneModule()
    {
        var patterns = PocBlockCatalog.Modules.SelectMany(m => m.Info.Patterns).ToList();
        Assert.Equal(patterns.Count, patterns.Distinct(StringComparer.Ordinal).Count());
        Assert.All(PocBlockCatalog.Modules.Where(m => m.Info.Patterns.Count > 0), m => Assert.True(m.Info.ObjectBound));
    }

    [Fact]
    public void EveryComponent_IsInTheHandoffComponentMap()
    {
        using var map = JsonDocument.Parse(File.ReadAllText(Path.Combine(PocShellSource.Directory(), "handoff", "component-map.json")));
        var keys = map.RootElement.GetProperty("components").EnumerateArray()
            .Select(c => c.GetProperty("poc").GetString()).ToHashSet(StringComparer.Ordinal);
        foreach (var module in PocBlockCatalog.Modules)
        {
            if (module.Info.Type == PocBlockType.Custom)
                Assert.Null(module.Info.Component); // khối tự viết không có thành phần thư viện
            else
                Assert.Contains(module.Info.Component!, keys);
        }
    }

    [Fact]
    public void EveryAsset_IsInTheShellManifest()
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(PocShellSource.Directory(), "manifest.json")));
        var files = manifest.RootElement.GetProperty("styles").EnumerateArray()
            .Concat(manifest.RootElement.GetProperty("scripts").EnumerateArray())
            .Select(f => f.GetString()).ToHashSet(StringComparer.Ordinal);
        foreach (var module in PocBlockCatalog.Modules)
            foreach (var asset in module.Info.Assets)
                Assert.True(files.Contains(asset), $"{module.Info.Type}: {asset} is not in manifest.json");
    }

    [Fact]
    public void PromptReference_ListsEveryType_AndReplacesThePlaceholder()
    {
        var reference = PocBlockCatalog.PromptReference();
        foreach (var type in PocBlockCatalog.Types)
            Assert.Single(reference.Split('\n'), line => line.StartsWith($"  • `{type}` — ", StringComparison.Ordinal));

        var template = File.ReadAllText(Path.Combine(PocShellSource.Directory(), "..", "..", "Developer", "poc-preview-spec.v1.md"));
        Assert.Single(template.Split("{{block_catalog}}")[1..]);

        var prompt = new WorkflowTaskPromptBuilder(new StubPrompts())
            .Build(AgentTaskType.PocPreview, "the spec", useBoschTemplate: false, pocScreenSpec: true);
        Assert.Equal("SPEC:the spec\n" + reference, prompt);
    }

    [Fact]
    public void EveryModule_HasASample_ThatValidates_Renders_IsAnchored_AndIsInTheHandoff()
    {
        Assert.Equal(PocBlockCatalog.Types.OrderBy(t => t, StringComparer.Ordinal), Samples.Keys.OrderBy(t => t, StringComparer.Ordinal));
        // Khối cây cần một trường cha cùng loại — thêm vào loại nghỉ (nhóm loại nghỉ) chỉ cho mẫu ở đây.
        var blueprint = PocScreenSpecTests.Blueprint();
        blueprint.Objects.Single(o => o.Name == "Leave Type").Fields
            .Add(new UxField { Name = "Parent Type", Type = UxFieldType.Reference, Reference = "Leave Type" });
        var model = new PocSpecModel(blueprint);
        foreach (var module in PocBlockCatalog.Modules)
        {
            var type = module.Info.Type;
            var json = PocScreenSpecTests.WithScreen($$"""{ "screen": "My Requests", "blocks": [ {{Samples[type]}} ] }""");
            var spec = PocSpecStore.Parse(json, out var error) ?? throw new InvalidOperationException(error);
            Assert.True(PocSpecValidator.Validate(model, spec).Errors.Count == 0, type + ": " + PocSpecValidator.Validate(model, spec).ToText());

            var rendering = PocSpecRenderer.Render(model, spec);
            var block = Assert.Single(rendering.Blocks, b => b.Screen == "My Requests");
            Assert.Equal(type, block.Type);
            Assert.Equal("my-requests-s", block.Key);
            Assert.Contains($"data-poc-block=\"my-requests-s\" data-poc-block-type=\"{type}\"", rendering.Content);

            var handoff = PocUiSpecWriter.Write(new PocUiSpecInput(model, spec, rendering, "P", "1", null, new DateTime(2026, 1, 1)));
            Assert.Contains($"- **{module.Info.Title}** `my-requests-s`", handoff);
        }
    }

    [Fact]
    public void UnknownType_ListsTheCatalogTypes()
    {
        var model = new PocSpecModel(PocScreenSpecTests.Blueprint());
        var json = PocScreenSpecTests.WithScreen("""{ "screen": "My Requests", "blocks": [ { "type": "map", "id": "m" } ] }""");
        var spec = PocSpecStore.Parse(json, out var error) ?? throw new InvalidOperationException(error);
        var message = Assert.Single(PocSpecValidator.Validate(model, spec).Errors);
        Assert.EndsWith("Types: " + string.Join(", ", PocBlockCatalog.Types) + ".", message);
    }

    private sealed class StubPrompts : PromptTemplateService
    {
        public StubPrompts() : base(null!) { }

        public override string Get(string relativePath) =>
            relativePath == "Developer/poc-preview-spec.v1.md" ? "SPEC:{{input}}\n{{block_catalog}}" : "BASE:{{input}}";
    }
}
