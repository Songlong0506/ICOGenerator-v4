using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Poc;
using ICOGenerator.Services.Poc.Spec;
using ICOGenerator.Services.Poc.Spec.Blocks;
using ICOGenerator.Services.Requirements.Ux;
using Xunit;

namespace ICOGenerator.Tests.Poc;

/// <summary>
/// Ca gốc E2E "MES Pushbelt" (điều hành sản xuất xưởng dây đai CVT): operator đeo găng bị đưa vào kanban 18 line, màn
/// TV andon là một widget dưới đáy bảng quản trị, dashboard chỉ có "OEE 20.1%" trơn và bảng có Edit/Delete, Operator
/// thấy nút của QC, khung chi tiết lấy "3" (Attempt Number) làm tiêu đề, thẻ line lặp "Line Name: RING-01".
/// Test chốt từng sửa: hai dạng màn hiện trường (<c>station</c>, <c>display</c>) từ bản thiết kế tới khối POC; nút
/// mang vai làm được nó; bảng trên dashboard chỉ đọc và đối tượng không phải danh mục không tự có Sửa/Xoá; KPI có mục
/// tiêu tự tô màu; Pareto / waterfall; tô màu ô theo ngưỡng; chọn tiêu đề / thông tin trên thẻ.
/// </summary>
public sealed class PocShopfloorTests
{
    internal static UxBlueprint Blueprint()
    {
        var line = new UxObject
        {
            Name = "Line",
            States = { "Running", "Stopped", "Changeover", "Waiting QC" },
            Fields =
            {
                new UxField { Name = "Line Name", Required = true, Unique = true },
                new UxField { Name = "Stage", Type = UxFieldType.Enum, Options = { "Ring", "Assembly" } },
                new UxField { Name = "Standard Speed", Type = UxFieldType.Number },
                new UxField { Name = "Current Order", Type = UxFieldType.Text },
                new UxField { Name = "Status Since", Type = UxFieldType.DateTime, System = true },
                new UxField { Name = "Status", Type = UxFieldType.Enum, System = true, Options = { "Running", "Stopped", "Changeover", "Waiting QC" } }
            }
        };
        var sample = new UxObject
        {
            Name = "First Sample",
            States = { "Waiting", "Passed", "Failed" },
            Fields =
            {
                new UxField { Name = "Line", Type = UxFieldType.Reference, Reference = "Line" },
                new UxField { Name = "Production Order", Type = UxFieldType.Text },
                new UxField { Name = "Attempt Number", Type = UxFieldType.Number },
                new UxField { Name = "Status", Type = UxFieldType.Enum, System = true, Options = { "Waiting", "Passed", "Failed" } }
            }
        };
        var output = new UxObject
        {
            Name = "Hourly Output",
            Fields =
            {
                new UxField { Name = "Line", Type = UxFieldType.Reference, Reference = "Line" },
                new UxField { Name = "Hour", Type = UxFieldType.Text },
                new UxField { Name = "OK Quantity", Type = UxFieldType.Number },
                new UxField { Name = "Achievement", Type = UxFieldType.Number },
                new UxField { Name = "Reason", Type = UxFieldType.Text }
            }
        };
        return new UxBlueprint
        {
            Objects = { line, sample, output },
            Tasks =
            {
                new UxTask { Id = "T-1", Name = "Báo dừng máy", Object = "Line", Kind = UxTaskKind.Transition, FromState = "Running", ToState = "Stopped", Actors = { "Operator" } },
                new UxTask { Id = "T-2", Name = "Máy chạy lại", Object = "Line", Kind = UxTaskKind.Transition, FromState = "Stopped", ToState = "Running", Actors = { "Operator", "Shift Leader" } },
                new UxTask { Id = "T-3", Name = "Xem andon trên TV", Object = "Line", Kind = UxTaskKind.Browse, Actors = { "Operator", "Shift Leader", "QC" } },
                new UxTask { Id = "T-4", Name = "Xem bảng line", Object = "Line", Kind = UxTaskKind.Browse, Actors = { "Shift Leader" } },
                new UxTask { Id = "T-5", Name = "QC duyệt mẫu đầu", Object = "First Sample", Kind = UxTaskKind.Transition, FromState = "Waiting", ToState = "Passed", Actors = { "QC" } },
                new UxTask { Id = "T-6", Name = "QC ghi mẫu không đạt", Object = "First Sample", Kind = UxTaskKind.Transition, FromState = "Waiting", ToState = "Failed", Actors = { "QC" } },
                new UxTask { Id = "T-7", Name = "Gửi lại mẫu", Object = "First Sample", Kind = UxTaskKind.Transition, FromState = "Failed", ToState = "Waiting", Actors = { "Operator" } },
                new UxTask { Id = "T-8", Name = "Xem mẫu đầu", Object = "First Sample", Kind = UxTaskKind.View, Actors = { "QC", "Operator" } },
                new UxTask { Id = "T-9", Name = "Xem sản lượng theo giờ", Object = "Hourly Output", Kind = UxTaskKind.Report, Actors = { "Shift Leader" } }
            },
            Screens =
            {
                new UxScreen
                {
                    Id = "S-1", Name = "Line Board", Pattern = UxPattern.Board, Object = "Line", Audience = { "Shift Leader" },
                    Actions = { new UxAction { Task = "T-4", Label = "View Lines", Placement = UxPlacement.Filter } }
                },
                new UxScreen
                {
                    Id = "S-2", Name = "Line Station", Pattern = UxPattern.Station, Object = "Line", Audience = { "Operator", "Shift Leader" },
                    Actions =
                    {
                        new UxAction { Task = "T-1", Label = "Report Stop", Placement = UxPlacement.Toolbar, Prominence = UxProminence.Primary, WhenState = "Running" },
                        new UxAction { Task = "T-2", Label = "Resume Line", Placement = UxPlacement.Toolbar, WhenState = "Stopped" }
                    }
                },
                new UxScreen
                {
                    Id = "S-3", Name = "Andon Display", Pattern = UxPattern.Display, Object = "Line", Audience = { "Operator", "Shift Leader", "QC" },
                    Actions = { new UxAction { Task = "T-3", Label = "Andon Status", Placement = UxPlacement.Section } }
                },
                new UxScreen
                {
                    Id = "S-4", Name = "First Sample List", Pattern = UxPattern.List, Object = "First Sample", Audience = { "QC", "Operator" },
                    Actions =
                    {
                        new UxAction { Task = "T-8", Label = "Open Sample", Placement = UxPlacement.Row },
                        new UxAction { Task = "T-5", Label = "Approve First Sample", Placement = UxPlacement.Row, Prominence = UxProminence.Primary, WhenState = "Waiting" },
                        new UxAction { Task = "T-6", Label = "Record Failed Sample", Placement = UxPlacement.Row, WhenState = "Waiting" },
                        new UxAction { Task = "T-7", Label = "Resend Sample", Placement = UxPlacement.Row, WhenState = "Failed" }
                    }
                },
                new UxScreen
                {
                    Id = "S-5", Name = "Production Dashboard", Pattern = UxPattern.Dashboard, Audience = { "Shift Leader" },
                    Actions = { new UxAction { Task = "T-9", Label = "Hourly Output Report", Placement = UxPlacement.Section } }
                }
            },
            Navigation =
            {
                new UxNavigation { Role = "Operator", Items = { new UxNavItem { Label = "Line Station", Screen = "Line Station" }, new UxNavItem { Label = "First Sample List", Screen = "First Sample List" }, new UxNavItem { Label = "Andon Display", Screen = "Andon Display" } } },
                new UxNavigation { Role = "Shift Leader", Items = { new UxNavItem { Label = "Production Dashboard", Screen = "Production Dashboard" }, new UxNavItem { Label = "Line Board", Screen = "Line Board" }, new UxNavItem { Label = "Line Station", Screen = "Line Station" }, new UxNavItem { Label = "Andon Display", Screen = "Andon Display" } } },
                new UxNavigation { Role = "QC", Items = { new UxNavItem { Label = "First Sample List", Screen = "First Sample List" }, new UxNavItem { Label = "Andon Display", Screen = "Andon Display" } } }
            }
        };
    }

    internal const string Data = """
        {
          "Line": [
            { "Line Name": "RING-01", "Stage": "Ring", "Standard Speed": 10, "Current Order": "LSX-1001", "Status Since": "2026-12-20T06:00", "Status": "Running" },
            { "Line Name": "RING-02", "Stage": "Ring", "Standard Speed": 12, "Current Order": "LSX-1002", "Status Since": "2026-12-20T07:40", "Status": "Stopped" },
            { "Line Name": "ASSY-01", "Stage": "Assembly", "Standard Speed": 6, "Current Order": "LSX-1003", "Status Since": "2026-12-20T07:10", "Status": "Waiting QC" } ],
          "First Sample": [
            { "Line": "ASSY-01", "Production Order": "LSX-1003", "Attempt Number": 3, "Status": "Waiting" },
            { "Line": "RING-02", "Production Order": "LSX-1002", "Attempt Number": 1, "Status": "Failed" } ],
          "Hourly Output": [
            { "Line": "RING-01", "Hour": "06:00", "OK Quantity": 480, "Achievement": 82, "Reason": "Material late" },
            { "Line": "RING-01", "Hour": "07:00", "OK Quantity": 590, "Achievement": 95, "Reason": "" },
            { "Line": "RING-01", "Hour": "08:00", "OK Quantity": 640, "Achievement": 104, "Reason": "" } ]
        }
        """;

    private static (PocSpecRendering Rendering, IDocument Doc) Render(string screens, UxBlueprint? blueprint = null)
    {
        var model = new PocSpecModel(blueprint ?? Blueprint());
        var spec = PocSpecStore.Parse("{ \"schemaVersion\": 1, \"appName\": \"MES\", \"data\": " + Data + ", \"screens\": [ " + screens + " ] }", out var error)
                   ?? throw new InvalidOperationException(error);
        var check = PocSpecValidator.Validate(model, spec);
        Assert.True(check.Ok, check.ToText());
        var rendering = PocSpecRenderer.Render(model, spec);
        return (rendering, new HtmlParser().ParseDocument("<!doctype html><html><body>" + rendering.Content + "</body></html>"));
    }

    private static IElement View(IDocument doc, string screen) => doc.QuerySelector($"section[data-view=\"{screen}\"]")!;

    // ---- 1. hai dạng màn hiện trường ----

    [Fact]
    public void StationScreen_DefaultsToTheStationBlock_OneRecordAtATime_WithLargeStateButtons()
    {
        var (_, doc) = Render("""{ "screen": "Line Station" }""");
        var station = View(doc, "Line Station").QuerySelector(".station")!;
        Assert.NotNull(station.QuerySelector("select[data-station-pick]"));
        var cards = station.QuerySelectorAll(".station-card[data-id]");
        Assert.Equal(3, cards.Length);
        Assert.Single(cards, c => !c.HasAttribute("hidden"));

        var running = cards[0];
        Assert.Contains("tone-success", running.ClassName);                         // andon: running = green
        Assert.Contains("tone-danger", cards[1].ClassName);                         // stopped = red
        Assert.Equal("2026-12-20T06:00", running.QuerySelector("[data-since]")!.GetAttribute("data-since"));
        var stop = running.QuerySelector(".station-actions [data-poc-action=\"T-1\"]")!;
        Assert.False(stop.HasAttribute("hidden"));
        Assert.True(running.QuerySelector(".station-actions [data-poc-action=\"T-2\"]")!.HasAttribute("hidden"));
        Assert.Null(station.QuerySelector(".dropdown"));                            // every on-site action is a big button
    }

    [Fact]
    public void DisplayScreen_IsTilesInAndonColours_GroupedByStage_WithFullScreen_AndNoActionButton()
    {
        var (_, doc) = Render("""{ "screen": "Andon Display", "blocks": [ { "type": "display", "id": "tv", "object": "Line", "groupBy": "Stage", "fields": ["Current Order"] } ] }""");
        var board = View(doc, "Andon Display").QuerySelector(".tv-board")!;
        Assert.Equal(new[] { "Ring", "Assembly" }, board.QuerySelectorAll(".tv-group-head").Select(h => h.TextContent).ToArray());
        Assert.Equal(3, board.QuerySelectorAll(".tv-tile[data-id]").Length);
        Assert.Contains("tone-warning", board.QuerySelectorAll(".tv-tile")[2].ClassName);   // Waiting QC = amber
        Assert.NotNull(board.QuerySelector("[data-tv-full]"));
        Assert.Null(board.QuerySelector("[data-poc-action]"));
        Assert.Contains("Andon Status", board.TextContent);                         // the read action is the board's title
    }

    [Fact]
    public void Audit_FlagsAStationScreenBuiltAsAnotherShape()
    {
        var shapes = typeof(PocAudit).GetField("PatternBlocks", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .GetValue(null) as (string Pattern, string Block, string Fix)[];
        Assert.Contains(shapes!, s => s.Pattern == UxPattern.Station && s.Block.Contains(".station-card"));
        Assert.Contains(shapes!, s => s.Pattern == UxPattern.Display && s.Block.Contains(".tv-tile"));
    }

    [Theory]
    [InlineData("kiosk", UxPattern.Station)]
    [InlineData("Workstation", UxPattern.Station)]
    [InlineData("andon", UxPattern.Display)]
    [InlineData("TV display", UxPattern.Display)]
    [InlineData("board", UxPattern.Board)]
    public void NormalizePattern_ReadsShopfloorWords(string raw, string expected) =>
        Assert.Equal(expected, UxBlueprintBuilder.NormalizePattern(raw));

    [Fact]
    public void Lint_StationBesideTheHome_IsNotADuplicateHome_ButADisplayCarryingWritesIsAnError()
    {
        var bp = Blueprint();
        var findings = UxBlueprintLint.Check(bp, null);
        Assert.DoesNotContain(findings, f => f.Code == UxLintCode.DuplicateHome);
        Assert.DoesNotContain(findings, f => f.Code == UxLintCode.DisplayWithEdits);
        Assert.DoesNotContain(findings, f => f.Code == UxLintCode.ThinScreen && f.Subject == "Andon Display");

        bp.Screens[2].Actions.Add(new UxAction { Task = "T-1", Label = "Report Stop", Placement = UxPlacement.Toolbar });
        Assert.Contains(UxBlueprintLint.Check(bp, null), f => f.Code == UxLintCode.DisplayWithEdits && f.Subject == "Andon Display");
    }

    [Theory]
    [InlineData("Stopped", PocStatusTone.Danger)]
    [InlineData("Escalated", PocStatusTone.Danger)]
    [InlineData("Changeover", PocStatusTone.Warning)]
    public void StatusTones_KnowTheShopfloorWords(string state, string tone) => Assert.Equal(tone, PocStatusTone.Of(state));

    // ---- 4. nút mang vai làm được nó ----

    [Fact]
    public void ActionButtons_CarryTheRolesOfTheirTask_SoOtherRolesDoNotSeeThem()
    {
        var (_, doc) = Render("""{ "screen": "First Sample List" }""");
        var view = View(doc, "First Sample List");
        Assert.Equal("qc", view.QuerySelector("[data-poc-action=\"T-5\"]")!.GetAttribute("data-poc-roles"));
        Assert.Equal("operator", view.QuerySelector("[data-poc-action=\"T-7\"]")!.GetAttribute("data-poc-roles"));
        // QC and Operator both open a sample: two of three roles, still tagged.
        Assert.Equal("operator qc", view.QuerySelector("[data-poc-action=\"T-8\"]")!.GetAttribute("data-poc-roles"));
        Assert.Equal("shift-leader", PocRenderKit.RoleKey(" Shift  Leader "));
    }

    // ---- 3. tiêu đề, thẻ, nút trên dòng ----

    [Fact]
    public void ACountNamedNumber_IsNotAKey_TheRecordIsNamedByItsReferences()
    {
        var sample = Blueprint().Objects[1];
        Assert.Null(PocSpecModel.KeyField(sample));
        Assert.Equal(new[] { "Line", "Production Order" }, PocSpecModel.CaptionFields(sample).Select(f => f.Name).ToArray());
    }

    [Fact]
    public void WideTableRow_WithMoreThanTwoButtons_KeepsThePrimaryAndFoldsTheRest()
    {
        var (_, doc) = Render("""{ "screen": "First Sample List" }""");
        var row = View(doc, "First Sample List").QuerySelectorAll("tbody tr[data-id]")[0];
        var inline = row.QuerySelectorAll("td:last-child > button[data-poc-action]").Select(b => b.GetAttribute("data-poc-action")).ToArray();
        Assert.Equal(new[] { "T-5" }, inline);
        Assert.NotNull(row.QuerySelector(".dropdown-menu [data-poc-action=\"T-6\"]"));
    }

    [Fact]
    public void BoardCard_DoesNotRepeatItsTitle_OrTheStatusOfItsColumn()
    {
        var (_, doc) = Render("""{ "screen": "Line Board", "blocks": [ { "type": "board", "object": "Line", "columns": ["Line Name", "Stage", "Current Order", "Status"] } ] }""");
        var card = View(doc, "Line Board").QuerySelector(".board-card")!;
        Assert.Equal("RING-01", card.QuerySelector(".cell-main")!.TextContent);
        Assert.Null(card.QuerySelector(".cell-sub"));
        var lines = card.QuerySelectorAll(".small").Select(e => e.TextContent).ToArray();
        Assert.DoesNotContain(lines, l => l.StartsWith("Line Name") || l.StartsWith("Status"));
        Assert.Contains(lines, l => l.StartsWith("Current Order"));
    }

    // ---- 2. dashboard ----

    [Fact]
    public void DashboardTable_IsReadOnly_AndANonCatalogObjectGetsNoDefaultEditDelete()
    {
        var (_, doc) = Render("""{ "screen": "Production Dashboard", "blocks": [ { "type": "table", "id": "hours", "object": "Hourly Output", "task": "T-9", "columns": ["Line", "Hour", "OK Quantity", "Achievement"] } ] }""");
        var table = View(doc, "Production Dashboard").QuerySelector("table")!;
        Assert.False(table.HasAttribute("data-crud-table"));
        Assert.Null(table.QuerySelector("[data-crud-edit], [data-crud-delete]"));
        Assert.Empty(table.QuerySelectorAll("th[data-actions]"));
    }

    [Fact]
    public void KpiWithTarget_IsColouredByTheNumber_AndShowsTheTarget()
    {
        var (_, doc) = Render("""
            { "screen": "Production Dashboard", "blocks": [ { "type": "kpis", "items": [
              { "label": "Avg achievement", "object": "Hourly Output", "aggregate": "avg", "field": "Achievement", "suffix": "%", "target": 95, "tone": "good" },
              { "label": "Stopped lines", "object": "Line", "where": { "Status": "Stopped" }, "target": 0, "better": "lower" } ] } ] }
            """);
        var kpis = View(doc, "Production Dashboard").QuerySelectorAll(".kpi.has-target");
        Assert.Contains("is-warn", kpis[0].ClassName);                              // avg 93.67: short of 95 by < 10%, the declared "good" tone is ignored
        Assert.Equal("Target 95%", kpis[0].QuerySelector(".kpi-target")!.TextContent);
        Assert.Contains("is-bad", kpis[1].ClassName);
        Assert.Equal("Target ≤ 0", kpis[1].QuerySelector(".kpi-target")!.TextContent);
    }

    [Theory]
    [InlineData(90, 100, false, "warn")]
    [InlineData(89, 100, false, "bad")]
    [InlineData(100, 100, false, "good")]
    [InlineData(2.1, 2, true, "warn")]
    [InlineData(3, 2, true, "bad")]
    public void GoalTone_IsTenPercentBand(double value, double target, bool lower, string tone) =>
        Assert.Equal(tone, PocKpisBlock.GoalTone((decimal)value, (decimal)target, lower));

    [Fact]
    public void ParetoAndWaterfall_AreRankedCharts_TheWaterfallStartsFromAMetric()
    {
        var (_, doc) = Render("""
            { "screen": "Production Dashboard", "blocks": [
              { "type": "chart", "id": "causes", "object": "Hourly Output", "chart": "pareto", "groupBy": "Hour", "aggregate": "sum", "field": "OK Quantity" },
              { "type": "chart", "id": "loss", "object": "Hourly Output", "chart": "waterfall", "groupBy": "Hour", "aggregate": "sum", "field": "OK Quantity",
                "items": [ { "label": "Planned", "object": "Line", "aggregate": "sum", "field": "Standard Speed" } ] } ] }
            """);
        var charts = View(doc, "Production Dashboard").QuerySelectorAll("[data-chart]");
        var pareto = System.Text.Json.JsonDocument.Parse(charts[0].GetAttribute("data-chart")!).RootElement;
        Assert.Equal("pareto", pareto.GetProperty("type").GetString());
        Assert.Equal(new[] { "08:00", "07:00", "06:00" }, pareto.GetProperty("labels").EnumerateArray().Select(l => l.GetString()).ToArray());
        var waterfall = System.Text.Json.JsonDocument.Parse(charts[1].GetAttribute("data-chart")!).RootElement;
        Assert.Equal(28m, waterfall.GetProperty("start").GetProperty("value").GetDecimal());
        Assert.Equal("Line", waterfall.GetProperty("source").GetProperty("start").GetProperty("object").GetString());
    }

    [Fact]
    public void TableHighlights_ColourTheCells_FirstMatchingRuleWins()
    {
        var (_, doc) = Render("""
            { "screen": "Production Dashboard", "blocks": [ { "type": "table", "object": "Hourly Output", "columns": ["Hour", "Achievement"], "highlights": [
              { "field": "Achievement", "below": 90, "tone": "bad" }, { "field": "Achievement", "below": 100, "tone": "warn" }, { "field": "Achievement", "above": 100, "tone": "good" } ] } ] }
            """);
        var table = View(doc, "Production Dashboard").QuerySelector("table")!;
        Assert.Contains("\"field\":\"achievement\"", table.GetAttribute("data-highlights"));
        var tones = table.QuerySelectorAll("tbody tr").Select(tr => tr.QuerySelectorAll("td")[1].ClassName ?? "").ToArray();
        Assert.Contains("cell-tone-bad", tones[0]);
        Assert.Contains("cell-tone-warn", tones[1]);
        Assert.Contains("cell-tone-good", tones[2]);
    }

    [Fact]
    public void Highlight_OnATextField_IsRejected()
    {
        var model = new PocSpecModel(Blueprint());
        var spec = PocSpecStore.Parse("{ \"schemaVersion\": 1, \"data\": " + Data + ", \"screens\": [ { \"screen\": \"Production Dashboard\", \"blocks\": [ { \"type\": \"table\", \"object\": \"Hourly Output\", \"highlights\": [ { \"field\": \"Reason\", \"below\": 1, \"tone\": \"bad\" } ] } ] } ] }", out _)!;
        var check = PocSpecValidator.Validate(model, spec);
        Assert.False(check.Ok);
        Assert.Contains(check.Errors, e => e.Contains("Reason"));
    }
}
