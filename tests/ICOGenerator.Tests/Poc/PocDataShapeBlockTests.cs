using System.Text.Json;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Poc.Spec;
using ICOGenerator.Services.Requirements.Ux;
using Xunit;

namespace ICOGenerator.Tests.Poc;

/// <summary>
/// Dữ liệu không phải danh sách phẳng: hình dạng đọc ở bước BA (<see cref="UxDataShapes"/>), các khối cây / dòng thời
/// gian / sơ đồ quan hệ dựng từ chính bản ghi mẫu, và bố cục hai cột (vùng top · main · side của khối).
/// </summary>
public sealed class PocDataShapeBlockTests
{
    private static UxBlueprint Blueprint()
    {
        var unit = new UxObject
        {
            Name = "Org Unit", IsCatalog = true,
            Fields =
            {
                new UxField { Name = "Name", Required = true, Unique = true },
                new UxField { Name = "Parent Unit", Type = UxFieldType.Reference, Reference = "Org Unit" },
                new UxField { Name = "Head", Type = UxFieldType.User }
            }
        };
        var project = new UxObject
        {
            Name = "Project", Shape = UxDataShape.Timeline,
            States = { "Planned", "Active", "Done" },
            Fields =
            {
                new UxField { Name = "Project Code", Required = true, Unique = true, System = true, Format = "PRJ-001" },
                new UxField { Name = "Name", Required = true },
                new UxField { Name = "Owner Unit", Type = UxFieldType.Reference, Reference = "Org Unit" },
                new UxField { Name = "Depends On", Type = UxFieldType.Reference, Reference = "Project" },
                new UxField { Name = "Start Date", Type = UxFieldType.Date, Required = true },
                new UxField { Name = "End Date", Type = UxFieldType.Date },
                new UxField { Name = "Status", Type = UxFieldType.Enum, Options = { "Planned", "Active", "Done" } }
            }
        };
        return new UxBlueprint
        {
            Objects = { unit, project },
            Tasks =
            {
                new UxTask { Id = "T-1", Name = "Create project", Object = "Project", Kind = UxTaskKind.Create },
                new UxTask { Id = "T-2", Name = "Start project", Object = "Project", Kind = UxTaskKind.Transition, FromState = "Planned", ToState = "Active" },
                new UxTask { Id = "T-3", Name = "Manage units", Object = "Org Unit", Kind = UxTaskKind.Configure }
            },
            Screens =
            {
                new UxScreen { Id = "S-1", Name = "Organization", Pattern = UxPattern.Tree, Object = "Org Unit", Audience = { "PMO" } },
                new UxScreen
                {
                    Id = "S-2", Name = "Roadmap", Pattern = UxPattern.Timeline, Object = "Project", Audience = { "PMO" },
                    Actions = { new UxAction { Task = "T-2", Label = "Start", Placement = UxPlacement.Row, WhenState = "Planned" } }
                },
                new UxScreen { Id = "S-3", Name = "Dependencies", Pattern = UxPattern.Graph, Object = "Project", Audience = { "PMO" } }
            },
            Navigation =
            {
                new UxNavigation
                {
                    Role = "PMO",
                    Items = { new UxNavItem { Label = "Organization", Screen = "Organization" }, new UxNavItem { Label = "Roadmap", Screen = "Roadmap" }, new UxNavItem { Label = "Dependencies", Screen = "Dependencies" } }
                }
            }
        };
    }

    private const string Data = """
        {
          "Org Unit": [
            { "Name": "Company" }, { "Name": "Sales", "Parent Unit": "Company" }, { "Name": "North", "Parent Unit": "Sales" }, { "Name": "IT", "Parent Unit": "Company" } ],
          "Project": [
            { "Project Code": "PRJ-001", "Name": "CRM", "Owner Unit": "Sales", "Start Date": "2026-01-05", "End Date": "2026-03-31", "Status": "Active" },
            { "Project Code": "PRJ-002", "Name": "Portal", "Owner Unit": "IT", "Depends On": "CRM", "Start Date": "2026-02-01", "End Date": "2026-02-28", "Status": "Planned" },
            { "Project Code": "PRJ-003", "Name": "Launch", "Depends On": "PRJ-002", "Start Date": "2026-04-01", "Status": "Planned" } ]
        }
        """;

    private static PocScreenSpec Spec(string screens, string data = Data) =>
        PocSpecStore.Parse("{ \"schemaVersion\": 1, \"appName\": \"PMO\", \"data\": " + data + ", \"screens\": [ " + screens + " ] }", out var error)
        ?? throw new InvalidOperationException(error);

    private static PocSpecModel Model() => new(Blueprint());

    private static IDocument Render(string screens, string data = Data)
    {
        var spec = Spec(screens, data);
        var check = PocSpecValidator.Validate(Model(), spec);
        Assert.True(check.Ok, check.ToText());
        var rendering = PocSpecRenderer.Render(Model(), spec);
        return new HtmlParser().ParseDocument("<!doctype html><html><body>" + rendering.Content + "</body></html>");
    }

    private static PocSpecValidation Validate(string screens, string data = Data) => PocSpecValidator.Validate(Model(), Spec(screens, data));

    private static JsonElement Json(IElement el, string attr) => JsonDocument.Parse(el.GetAttribute(attr)!).RootElement;

    // ---------------------------------------------------------------- hình dạng ở bước BA

    [Theory]
    [InlineData("tree", "tree")]
    [InlineData("Org chart", "tree")]
    [InlineData("hierarchy", "tree")]
    [InlineData("gantt", "timeline")]
    [InlineData("Roadmap", "timeline")]
    [InlineData("relations", "network")]
    [InlineData("graph", "network")]
    [InlineData("list", "")]
    [InlineData(null, "")]
    public void Shape_Normalize_AcceptsTheUsualWords(string? raw, string expected) =>
        Assert.Equal(expected, UxDataShapes.Normalize(raw));

    [Fact]
    public void Shape_IsInferredFromAParentField_WhenNotStated_AndTheStatedShapeWins()
    {
        var blueprint = Blueprint();
        Assert.Equal(UxDataShape.Tree, UxDataShapes.Of(blueprint.Objects[0]));        // Parent Unit → Org Unit
        Assert.Equal(UxDataShape.Timeline, UxDataShapes.Of(blueprint.Objects[1]));    // nêu rõ, dù có Depends On → Project
        Assert.Equal(string.Empty, UxDataShapes.Of(new UxObject { Name = "Note", Fields = { new UxField { Name = "Text" } } }));
        Assert.Equal(" [cây]", UxDataShapes.Tag(UxDataShape.Tree));
        Assert.Equal(string.Empty, UxDataShapes.Tag(string.Empty));
    }

    [Fact]
    public void Shape_Period_TakesStartAndEndByName_AndNeverASystemDate()
    {
        var obj = new UxObject
        {
            Name = "Leave",
            Fields =
            {
                new UxField { Name = "Created On", Type = UxFieldType.Date, System = true },
                new UxField { Name = "Due Date", Type = UxFieldType.Date },
                new UxField { Name = "From Date", Type = UxFieldType.Date }
            }
        };

        var (start, end) = UxDataShapes.Period(obj);

        Assert.Equal("From Date", start!.Name);
        Assert.Equal("Due Date", end!.Name);
    }

    // ---------------------------------------------------------------- khối cây

    [Fact]
    public void Tree_DrawsEveryRecord_WithItsParentResolvedFromTheName()
    {
        var doc = Render("""{ "screen": "Organization", "blocks": [ { "type": "tree", "id": "units", "object": "Org Unit" } ] }""");

        var chart = doc.QuerySelector("[data-poc-block-type='tree'] .org-chart#organization-units")!;
        Assert.Equal("Org Unit", chart.GetAttribute("data-poc-object"));
        var nodes = Json(chart, "data-org-chart").GetProperty("nodes").EnumerateArray().ToList();
        Assert.Equal(4, nodes.Count);
        string Parent(string title) => nodes.Single(n => n.GetProperty("title").GetString() == title).GetProperty("parent").GetString() ?? "";
        Assert.Equal("", Parent("Company"));
        Assert.Equal("Company", Parent("Sales"));
        Assert.Equal("Sales", Parent("North"));

        var bar = doc.QuerySelector(".viz-selection[data-viz-for='organization-units']")!;
        Assert.True(bar.HasAttribute("hidden"));
        Assert.NotNull(bar.QuerySelector("[data-viz-open]"));
    }

    [Fact]
    public void Tree_NeedsAParentThatPointsToItsOwnObject()
    {
        var check = Validate("""{ "screen": "Roadmap", "blocks": [ { "type": "tree", "id": "t", "object": "Project", "parent": "Owner Unit" } ] }""");

        Assert.Contains(check.Errors, e => e.Contains("parent 'Owner Unit' must be a reference field of Project that points to Project", StringComparison.Ordinal));
    }

    [Fact]
    public void Tree_WarnsAboutACycleInTheSampleData()
    {
        var data = Data.Replace("""{ "Name": "Company" }""", """{ "Name": "Company", "Parent Unit": "North" }""");

        var check = Validate("""{ "screen": "Organization", "blocks": [ { "type": "tree", "id": "units", "object": "Org Unit" } ] }""", data);

        Assert.True(check.Ok, check.ToText());
        Assert.Contains(check.Warnings, w => w.Contains("no root", StringComparison.Ordinal));
        Assert.Contains(check.Warnings, w => w.Contains("its own ancestor", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- khối dòng thời gian

    [Fact]
    public void Timeline_PlacesEachRecordFromStartToEnd_AndARecordWithoutEndIsAMilestone()
    {
        var doc = Render("""{ "screen": "Roadmap", "blocks": [ { "type": "timeline", "id": "plan", "object": "Project", "groupBy": "Owner Unit" } ] }""");

        var host = doc.QuerySelector("[data-poc-block-type='timeline'] .gantt#roadmap-plan")!;
        var spec = Json(host, "data-timeline");
        var items = spec.GetProperty("items").EnumerateArray().ToDictionary(i => i.GetProperty("title").GetString()!);
        Assert.Equal("2026-01-05", items["CRM"].GetProperty("start").GetString());
        Assert.Equal("2026-03-31", items["CRM"].GetProperty("end").GetString());
        Assert.False(items["CRM"].GetProperty("milestone").GetBoolean());
        Assert.True(items["Launch"].GetProperty("milestone").GetBoolean());
        Assert.Equal("2026-04-01", items["Launch"].GetProperty("end").GetString());
        Assert.Equal("Sales", items["CRM"].GetProperty("lane").GetString());
        Assert.Equal("startDate", spec.GetProperty("source").GetProperty("start").GetString());

        // Hành động dòng của màn đi vào thanh chọn, kèm trạng thái để chỉ hiện với bản ghi đúng trạng thái.
        var start = doc.QuerySelector(".viz-selection[data-viz-for='roadmap-plan'] [data-poc-action]")!;
        Assert.Equal("Start", start.TextContent.Trim());
        Assert.Equal("Planned", start.GetAttribute("data-when"));
    }

    [Fact]
    public void Timeline_OnAnObjectWithoutADate_IsAnError()
    {
        var check = Validate("""{ "screen": "Organization", "blocks": [ { "type": "timeline", "id": "t", "object": "Org Unit" } ] }""");

        Assert.Contains(check.Errors, e => e.Contains("a timeline needs a start date", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- khối sơ đồ quan hệ

    [Fact]
    public void Graph_LinksRecordsThroughEveryReferenceField_IncludingRecordsOfOtherObjects()
    {
        var doc = Render("""{ "screen": "Dependencies", "blocks": [ { "type": "graph", "id": "deps", "object": "Project" } ] }""");

        var spec = Json(doc.QuerySelector(".rel-graph#dependencies-deps")!, "data-graph");
        var nodes = spec.GetProperty("nodes").EnumerateArray().ToList();
        Assert.Equal(5, nodes.Count); // 3 dự án + Sales, IT
        Assert.Equal(2, nodes.Count(n => n.GetProperty("entity").GetString() != nodes[0].GetProperty("entity").GetString()));
        var edges = spec.GetProperty("edges").EnumerateArray().Select(e => e.GetProperty("label").GetString()).ToList();
        Assert.Equal(2, edges.Count(l => l == "Owner Unit"));
        Assert.Equal(2, edges.Count(l => l == "Depends On"));
    }

    [Fact]
    public void Graph_LinkMustBeAReferenceField()
    {
        var check = Validate("""{ "screen": "Dependencies", "blocks": [ { "type": "graph", "id": "g", "object": "Project", "links": ["Name"] } ] }""");

        Assert.Contains(check.Errors, e => e.Contains("link 'Name' must be a reference field", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- bố cục hai cột

    [Fact]
    public void Regions_PutSideBlocksBesideTheMainColumn_AndTopBlocksAboveBoth()
    {
        var doc = Render("""
            { "screen": "Roadmap", "blocks": [
              { "type": "alert", "id": "note", "region": "top", "text": "Plan freezes on Friday." },
              { "type": "timeline", "id": "plan", "object": "Project" },
              { "type": "kpis", "id": "kpi", "region": "side", "items": [ { "label": "Planned", "object": "Project", "where": { "Status": "Planned" } } ] } ] }
            """);

        var view = doc.QuerySelectorAll("section.page-view").Single(s => s.GetAttribute("data-view") == "Roadmap");
        var grid = view.QuerySelector(".page-grid")!;
        Assert.NotNull(grid.QuerySelector(".page-main [data-poc-block-type='timeline']"));
        Assert.NotNull(grid.QuerySelector("aside.page-side [data-poc-block-type='kpis']"));
        var alert = view.QuerySelector("[data-poc-block-type='alert']")!;
        Assert.Null(alert.Closest(".page-grid"));
        Assert.True(alert.CompareDocumentPosition(grid).HasFlag(DocumentPositions.Following));
    }

    [Fact]
    public void Regions_WithoutASideBlock_RenderTheBlocksInOneColumn()
    {
        var doc = Render("""{ "screen": "Roadmap", "blocks": [ { "type": "timeline", "id": "plan", "object": "Project", "region": "main" } ] }""");

        Assert.Null(doc.QuerySelector(".page-grid"));
    }

    [Fact]
    public void Regions_UnknownIsAnError_AndAWideBlockInTheSideColumnIsAWarning()
    {
        var unknown = Validate("""{ "screen": "Roadmap", "blocks": [ { "type": "timeline", "id": "plan", "object": "Project", "region": "left" } ] }""");
        Assert.Contains(unknown.Errors, e => e.Contains("region 'left'", StringComparison.Ordinal));

        var wide = Validate("""{ "screen": "Roadmap", "blocks": [ { "type": "timeline", "id": "plan", "object": "Project", "region": "side" } ] }""");
        Assert.True(wide.Ok, wide.ToText());
        Assert.Contains(wide.Warnings, w => w.Contains("side", StringComparison.Ordinal));
    }
}
