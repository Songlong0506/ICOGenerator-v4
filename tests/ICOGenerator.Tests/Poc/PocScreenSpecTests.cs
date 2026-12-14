using System.Text.Json;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Poc;
using ICOGenerator.Services.Poc.Spec;
using ICOGenerator.Services.Tools;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ICOGenerator.Tests.Poc;

// Định dạng spec của POC: model viết ĐẶC TẢ MÀN HÌNH, code dựng HTML tất định từ đó + bản thiết kế UX. Bộ test giữ
// các chốt mà cả bản demo dựa vào: mọi hành động § 6c có mặt đúng nhãn/đúng màn, nút `when` ẩn đúng dòng, danh mục
// đi engine CRUD, số trên thẻ KPI tính từ dữ liệu, validator từ chối thứ không có trong thiết kế, và các tool.
public sealed class PocScreenSpecTests : IDisposable
{
    // ---------------------------------------------------------------- bản thiết kế mẫu

    internal static UxBlueprint Blueprint()
    {
        var leaveType = new UxObject
        {
            Name = "Leave Type", IsCatalog = true,
            Fields =
            {
                new UxField { Name = "Name", Required = true, Unique = true, MaxLength = 40 },
                new UxField { Name = "Status", Type = UxFieldType.Enum, Options = { "Active", "Inactive" } }
            }
        };
        var request = new UxObject
        {
            Name = "Leave Request",
            States = { "Draft", "Submitted", "Approved", "Rejected" },
            Fields =
            {
                new UxField { Name = "Request ID", Required = true, Unique = true, System = true, Format = "LR-0001" },
                new UxField { Name = "Title", Required = true, MaxLength = 80 },
                new UxField { Name = "Leave Type", Type = UxFieldType.Reference, Reference = "Leave Type", Required = true },
                new UxField { Name = "Days", Type = UxFieldType.Number, Min = 0.5m, Max = 30, Required = true, ErrorMessage = "Days must be between 0.5 and 30." },
                new UxField { Name = "Start Date", Type = UxFieldType.Date, Required = true },
                new UxField { Name = "Status", Type = UxFieldType.Enum, Options = { "Draft", "Submitted", "Approved", "Rejected" } },
                new UxField { Name = "Reason", Type = UxFieldType.LongText }
            }
        };

        return new UxBlueprint
        {
            Objects = { leaveType, request },
            Tasks =
            {
                new UxTask { Id = "T-1", Name = "Create request", Object = "Leave Request", Kind = UxTaskKind.Create },
                new UxTask { Id = "T-2", Name = "Submit request", Object = "Leave Request", Kind = UxTaskKind.Transition, FromState = "Draft", ToState = "Submitted" },
                new UxTask { Id = "T-3", Name = "Approve request", Object = "Leave Request", Kind = UxTaskKind.Transition, FromState = "Submitted", ToState = "Approved" },
                new UxTask { Id = "T-4", Name = "Reject request", Object = "Leave Request", Kind = UxTaskKind.Transition, FromState = "Submitted", ToState = "Rejected" },
                new UxTask { Id = "T-5", Name = "Manage leave types", Object = "Leave Type", Kind = UxTaskKind.Configure }
            },
            Screens =
            {
                new UxScreen { Id = "S-1", Name = "Overview", Pattern = UxPattern.Dashboard, Object = "Leave Request", Audience = { "Employee" } },
                new UxScreen
                {
                    Id = "S-2", Name = "My Requests", Pattern = UxPattern.List, Object = "Leave Request", Audience = { "Employee" },
                    Actions =
                    {
                        new UxAction { Task = "T-1", Label = "New Request", Placement = UxPlacement.Toolbar, Prominence = UxProminence.Primary, Form = UxFormMode.Modal },
                        new UxAction { Task = "T-2", Label = "Submit", Placement = UxPlacement.Row, WhenState = "Draft" }
                    }
                },
                new UxScreen
                {
                    Id = "S-3", Name = "Approval Queue", Pattern = UxPattern.Queue, Object = "Leave Request", Audience = { "Manager" },
                    Actions =
                    {
                        new UxAction { Task = "T-3", Label = "Approve", Placement = UxPlacement.Row, Prominence = UxProminence.Primary, WhenState = "Submitted" },
                        new UxAction { Task = "T-4", Label = "Reject", Placement = UxPlacement.Row, WhenState = "Submitted" }
                    }
                },
                new UxScreen
                {
                    Id = "S-4", Name = "Master Data", Pattern = UxPattern.MasterData, Audience = { "Manager" }, Tabs = { "Leave Type" },
                    Actions = { new UxAction { Task = "T-5", Label = "Add Leave Type", Placement = UxPlacement.Toolbar, Form = UxFormMode.Modal } }
                }
            },
            Navigation =
            {
                new UxNavigation { Role = "Employee", Items = { new UxNavItem { Label = "Overview", Screen = "Overview" }, new UxNavItem { Label = "My Requests", Screen = "My Requests" } } },
                new UxNavigation
                {
                    Role = "Manager",
                    Items =
                    {
                        new UxNavItem { Label = "Overview", Screen = "Overview" },
                        new UxNavItem { Label = "Approval Queue", Screen = "Approval Queue" },
                        new UxNavItem { Label = "Settings", Children = { new UxNavItem { Label = "Master Data", Screen = "Master Data" } } }
                    }
                }
            }
        };
    }

    private static PocSpecModel Model() => new(Blueprint());

    private static PocScreenSpec Spec(string json) => PocSpecStore.Parse(json, out var error) ?? throw new InvalidOperationException(error);

    internal const string Data = """
        {
          "schemaVersion": 1,
          "appName": "Leave Desk",
          "data": {
            "Leave Type": [ { "Name": "Annual", "Status": "Active" }, { "Name": "Sick", "Status": "Active" }, { "Name": "Unpaid", "Status": "Inactive" } ],
            "Leave Request": [
              { "Request ID": "LR-0001", "Title": "Nghỉ phép Tết", "Leave Type": "Annual", "Days": 3, "Start Date": "2027-01-28", "Status": "Draft" },
              { "Request ID": "LR-0002", "Title": "Khám bệnh", "Leave Type": "Sick", "Days": 1, "Start Date": "2026-12-03", "Status": "Submitted" },
              { "Request ID": "LR-0003", "Title": "Về quê", "Leave Type": "Annual", "Days": 2, "Start Date": "2026-11-20", "Status": "Submitted" },
              { "Request ID": "LR-0004", "Title": "Đám cưới", "Leave Type": "Annual", "Days": 3, "Start Date": "2026-10-10", "Status": "Approved" },
              { "Request ID": "LR-0005", "Title": "Việc riêng", "Leave Type": "Unpaid", "Days": 1, "Start Date": "2026-09-01", "Status": "Rejected" }
            ]
          },
          "screens": [
            { "screen": "Overview", "subtitle": "All requests of the plant", "blocks": [
              { "type": "kpis", "items": [
                { "label": "Pending approval", "icon": "hourglass-split", "tone": "warn", "object": "Leave Request", "where": { "Status": "Submitted" } },
                { "label": "Approved days", "tone": "good", "object": "Leave Request", "where": { "Status": "Approved" }, "aggregate": "sum", "field": "Days" } ] },
              { "type": "chart", "id": "by-status", "object": "Leave Request", "chart": "donut", "groupBy": "Status", "title": "Requests by status" } ] }
          ]
        }
        """;

    private static IDocument Render(out PocSpecRendering rendering, string json = Data)
    {
        rendering = PocSpecRenderer.Render(Model(), Spec(json));
        return new HtmlParser().ParseDocument("<!doctype html><html><body>" + rendering.Content + "</body></html>");
    }

    private static IElement Screen(IDocument doc, string name) =>
        doc.QuerySelectorAll("section.page-view").Single(s => s.GetAttribute("data-view") == name);

    // ---------------------------------------------------------------- bộ dựng

    [Fact]
    public void Render_EveryDesignScreenIsOneSection_AndTheFirstMenuLeafIsActive()
    {
        var doc = Render(out _);

        Assert.Equal(new[] { "Overview", "My Requests", "Approval Queue", "Master Data" },
            doc.QuerySelectorAll("section.page-view").Select(s => s.GetAttribute("data-view")));
        Assert.Equal("Overview", doc.QuerySelector("section.page-view.active")!.GetAttribute("data-view"));
    }

    [Fact]
    public void Render_EveryDesignActionIsAButtonWithItsExactLabel_OnItsOwnScreen()
    {
        var doc = Render(out _);

        foreach (var screen in Blueprint().Screens)
        foreach (var action in screen.Actions)
        {
            var buttons = Screen(doc, screen.Name).QuerySelectorAll($"[data-poc-action='{action.Task}']");
            Assert.True(buttons.Length > 0, $"'{action.Label}' ({action.Task}) is missing on {screen.Name}.");
            Assert.All(buttons, b => Assert.Equal(action.Label, b.TextContent.Trim()));
        }
    }

    [Fact]
    public void Render_WhenAction_ShowsOnlyOnRowsInThatState_AndCarriesItsTransition()
    {
        var doc = Render(out _);
        var rows = Screen(doc, "My Requests").QuerySelectorAll("tr[data-id]");

        var draft = rows.Single(r => r.GetAttribute("data-id") == "LR-0001");
        var submitted = rows.Single(r => r.GetAttribute("data-id") == "LR-0002");
        Assert.False(draft.QuerySelector("[data-poc-action='T-2']")!.HasAttribute("hidden"));
        Assert.True(submitted.QuerySelector("[data-poc-action='T-2']")!.HasAttribute("hidden"));

        var submit = draft.QuerySelector("[data-poc-action='T-2']")!;
        Assert.Equal("Draft", submit.GetAttribute("data-from"));
        Assert.Equal("Submitted", submit.GetAttribute("data-to"));
        Assert.Equal("Draft", submit.GetAttribute("data-when"));
    }

    [Fact]
    public void Render_PrimaryRowActionIsTheFilledButton()
    {
        var doc = Render(out _);
        var approve = Screen(doc, "Approval Queue").QuerySelector("tr[data-id='LR-0002'] [data-poc-action='T-3']")!;

        Assert.Contains("btn-primary", approve.ClassList);
    }

    [Fact]
    public void Render_CatalogTabRunsOnTheCrudEngine_WithActiveInactiveInsteadOfDelete()
    {
        var doc = Render(out _);
        var table = Screen(doc, "Master Data").QuerySelector("table[data-crud-table='leaveType']");

        Assert.NotNull(table);
        Assert.Equal("status", table!.GetAttribute("data-crud-status"));
        Assert.NotNull(doc.QuerySelector("form[data-crud-form='leaveType']"));
    }

    [Fact]
    public void Render_WorkflowObjectForm_IsAScriptForm_WithTheFieldCatalogRules()
    {
        var doc = Render(out _);
        var form = doc.QuerySelector("form[data-poc-form='leaveRequest']");

        Assert.NotNull(form);
        var days = form!.QuerySelector("[name='days']")!;
        Assert.True(days.HasAttribute("required"));
        Assert.Equal("0.5", days.GetAttribute("min"));
        Assert.Equal("30", days.GetAttribute("max"));
        Assert.Contains("Days must be between 0.5 and 30.", form.TextContent);
        // Trường hệ thống tự sinh (mã) không có ô nhập.
        Assert.Null(form.QuerySelector("[name='requestId']"));
        // Danh mục được trỏ tới lấy lựa chọn từ engine CRUD, nên giá trị ngừng dùng biến mất khỏi form.
        Assert.Equal("leaveType:name", form.QuerySelector("[name='leaveType']")!.GetAttribute("data-crud-options"));
    }

    [Fact]
    public void Render_KpiValuesAreComputedFromTheSampleData()
    {
        var doc = Render(out _);
        var values = Screen(doc, "Overview").QuerySelectorAll("[data-poc-metric]").Select(e => e.TextContent.Trim()).ToList();

        Assert.Equal(new[] { "2", "3" }, values); // 2 đơn Submitted; tổng ngày của đơn Approved = 3
    }

    [Fact]
    public void Render_ManagerOnlyScreens_AreLimitedToThatRole_AndTheEmployeeIsTheFirstRole()
    {
        Render(out var rendering);

        Assert.Equal(new[] { "Employee", "Manager" }, rendering.Roles);
        var queue = rendering.NavItems.Single(n => n.Label == "Approval Queue");
        Assert.Equal(new[] { "Manager" }, queue.Roles);
        var settings = rendering.NavItems.Single(n => n.Label == "Settings");
        Assert.Equal("Master Data", Assert.Single(settings.Children!).Label);
    }

    [Fact]
    public void Render_DataIsland_GivesTheScriptTheSameRecords_KeyedInCamelCase()
    {
        var doc = Render(out _);
        var island = doc.QuerySelector("template#pocData")!;
        using var json = JsonDocument.Parse(((AngleSharp.Html.Dom.IHtmlTemplateElement)island).Content.TextContent);

        var leave = json.RootElement.GetProperty("leaveRequest");
        Assert.Equal("requestId", leave.GetProperty("key").GetString());
        Assert.Equal("status", leave.GetProperty("status").GetString());
        var first = leave.GetProperty("records")[0];
        Assert.Equal("LR-0001", first.GetProperty("id").GetString());
        Assert.Equal("Nghỉ phép Tết", first.GetProperty("title").GetString());
        Assert.Equal(3, first.GetProperty("days").GetInt32());
    }

    [Fact]
    public void Render_DataIsland_DescribesEachObjectForTheShellRuntime()
    {
        var doc = Render(out _);
        var island = doc.QuerySelector("template#pocData")!;
        using var json = JsonDocument.Parse(((AngleSharp.Html.Dom.IHtmlTemplateElement)island).Content.TextContent);

        var leave = json.RootElement.GetProperty("leaveRequest");
        Assert.Equal("Leave Request", leave.GetProperty("name").GetString());
        Assert.Equal("Leave Requests", leave.GetProperty("plural").GetString());
        Assert.Equal("title", leave.GetProperty("title").GetString());
        Assert.Equal(new[] { "Draft", "Submitted", "Approved", "Rejected" },
            leave.GetProperty("states").EnumerateArray().Select(x => x.GetString()).ToArray());
        // Màu badge của từng trạng thái đi cùng dữ liệu, để dòng runtime vẽ lại trông y như dòng renderer dựng.
        Assert.Equal("danger", leave.GetProperty("tones").GetProperty("Rejected").GetString());
        Assert.Equal("success", leave.GetProperty("tones").GetProperty("Approved").GetString());

        var fields = leave.GetProperty("fields").EnumerateArray().ToDictionary(f => f.GetProperty("key").GetString()!);
        Assert.True(fields["requestId"].GetProperty("system").GetBoolean());
        Assert.Equal("number", fields["days"].GetProperty("type").GetString());
        Assert.True(fields["days"].GetProperty("required").GetBoolean());
        Assert.Equal("leaveType", fields["leaveType"].GetProperty("reference").GetString());
    }

    [Fact]
    public void Render_ViewsOfARecord_MarkWhatTheShellRuntimeRedraws()
    {
        var doc = Render(out _);
        var table = Screen(doc, "My Requests").QuerySelector("table[data-poc-entity='leaveRequest']");

        Assert.NotNull(table);
        // Cột mã gộp luôn tiêu đề: runtime biết dòng phụ của ô lấy trường nào.
        Assert.Equal("title", table!.QuerySelector("th[data-field='requestId']")!.GetAttribute("data-merge-title"));
        // Nút của dòng nằm sẵn trong một <template> ở cột thao tác: dòng runtime thêm vào có đủ nút như dòng renderer dựng.
        var template = (AngleSharp.Html.Dom.IHtmlTemplateElement)table.QuerySelector("th[data-actions] template[data-poc-row-actions]")!;
        var submit = template.Content.QuerySelector("[data-poc-action='T-2']")!;
        Assert.Equal("transition", submit.GetAttribute("data-poc-kind"));
        Assert.Equal("leaveRequest", submit.GetAttribute("data-poc-entity"));
        Assert.Equal("Submitted", submit.GetAttribute("data-to"));
        // Bộ lọc lọc theo khoá camelCase của trường, đúng khoá của bản ghi trong kho.
        foreach (var filter in Screen(doc, "My Requests").QuerySelectorAll("select[data-poc-filter]"))
            Assert.DoesNotContain(" ", filter.GetAttribute("data-field"));
    }

    [Fact]
    public void Render_IsDeterministic()
    {
        var first = PocSpecRenderer.Render(Model(), Spec(Data)).Content;
        var second = PocSpecRenderer.Render(Model(), Spec(Data)).Content;

        Assert.Equal(first, second);
    }

    [Fact]
    public void Render_CustomBlock_IsSanitizedAndReported()
    {
        const string json = """
            { "screens": [ { "screen": "Overview", "blocks": [
              { "type": "custom", "reason": "Shift roster grid", "html": "<div class='roster' onclick='steal()'>Grid<script>alert(1)</script><a href='javascript:x()'>x</a></div>" } ] } ] }
            """;
        var doc = Render(out var rendering, json);

        var roster = Screen(doc, "Overview").QuerySelector(".roster")!;
        Assert.False(roster.HasAttribute("onclick"));
        Assert.Empty(Screen(doc, "Overview").QuerySelectorAll("script"));
        Assert.DoesNotContain("javascript:", roster.InnerHtml);
        Assert.Contains(rendering.CustomBlocks, c => c.Contains("Shift roster grid"));
    }

    [Fact]
    public void Render_WithoutBlocks_UsesThePatternDefaults()
    {
        var doc = Render(out _, """{ "data": {} }""");

        Assert.NotNull(Screen(doc, "Overview").QuerySelector(".kpi-grid"));
        Assert.NotNull(Screen(doc, "My Requests").QuerySelector("table"));
        Assert.NotNull(Screen(doc, "Master Data").QuerySelector(".nav-tabs"));
    }

    // ---------------------------------------------------------------- bảng dữ liệu (đợt 5)

    // Dữ liệu mẫu của Data (hoặc dữ liệu thay thế) + một màn có đúng một khối.
    internal static string WithScreen(string screen, string data = "")
    {
        var head = data.Length > 0 ? "{ \"data\": " + data + ", " : Data[..Data.IndexOf("\"screens\"", StringComparison.Ordinal)];
        return head + "\"screens\": [ " + screen + " ] }";
    }

    internal static string TableSpec(int pageSize, string data = "") => WithScreen($$"""
        { "screen": "My Requests", "blocks": [
          { "type": "table", "id": "reqs", "object": "Leave Request", "columns": [ "Request ID", "Title", "Days", "Status" ], "filters": [ "Status" ], "pageSize": {{pageSize}} } ] }
        """, data);

    [Fact]
    public void Render_Table_ColumnsOfAFieldAreSortButtons_WithAriaSort()
    {
        var doc = Render(out _, TableSpec(0));
        var table = Screen(doc, "My Requests").QuerySelector("table#my-requests-reqs")!;

        var title = table.QuerySelector("th[data-field='title']")!;
        Assert.Equal("none", title.GetAttribute("aria-sort"));
        var button = title.QuerySelector("button.th-sort[data-sort]")!;
        Assert.Equal("button", button.GetAttribute("type"));
        Assert.Equal("Title", button.TextContent.Trim());
        // Cột thao tác không sắp xếp được.
        Assert.Null(table.QuerySelector("th[data-actions] [data-sort]"));
    }

    [Fact]
    public void Render_Table_DefaultPageSizeIsTen_AndTheFootCountsTheRows()
    {
        var doc = Render(out _, TableSpec(0));
        var table = Screen(doc, "My Requests").QuerySelector("table#my-requests-reqs")!;

        Assert.Equal("10", table.GetAttribute("data-page-size"));
        var foot = Screen(doc, "My Requests").QuerySelector(".table-foot[data-pager-for='#my-requests-reqs']")!;
        Assert.Equal("5 leave requests", foot.QuerySelector(".table-count")!.TextContent);
        // Năm dòng vừa một trang: không có thanh phân trang.
        Assert.True(foot.QuerySelector("nav")!.HasAttribute("hidden"));
    }

    [Fact]
    public void Render_Table_SmallPage_ShowsTheRangeAndThePager()
    {
        var doc = Render(out _, TableSpec(3));
        var table = Screen(doc, "My Requests").QuerySelector("table#my-requests-reqs")!;

        // Dưới mức tối thiểu thì kẹp lên 5 — và 5 dòng vẫn vừa một trang.
        Assert.Equal("5", table.GetAttribute("data-page-size"));

        doc = Render(out _, TableSpec(200));
        table = Screen(doc, "My Requests").QuerySelector("table#my-requests-reqs")!;
        Assert.Equal("100", table.GetAttribute("data-page-size"));
        // Trang dài cuộn trong khung bảng, tiêu đề cột dính trên cùng.
        Assert.Contains("table-scroll", table.ParentElement!.ClassList);
    }

    [Fact]
    public void Render_Table_MoreRowsThanAPage_SaysShowingFirstPage()
    {
        var rows = string.Join(",", Enumerable.Range(1, 7).Select(i =>
            $"{{ \"Request ID\": \"LR-{i:0000}\", \"Title\": \"R{i}\", \"Leave Type\": \"Annual\", \"Days\": 1, \"Start Date\": \"2026-10-0{i}\", \"Status\": \"Draft\" }}"));
        var json = TableSpec(5, "{ \"Leave Type\": [ { \"Name\": \"Annual\", \"Status\": \"Active\" } ], \"Leave Request\": [" + rows + "] }");
        var doc = Render(out _, json);
        var foot = Screen(doc, "My Requests").QuerySelector(".table-foot[data-pager-for='#my-requests-reqs']")!;

        Assert.Equal("Showing 1–5 of 7 leave requests", foot.QuerySelector(".table-count")!.TextContent);
        Assert.False(foot.QuerySelector("nav")!.HasAttribute("hidden"));
        Assert.Equal("polite", foot.QuerySelector(".table-count")!.GetAttribute("aria-live"));
    }

    [Fact]
    public void Render_Table_ToolbarHasAClearButtonAndAChipRow_HiddenUntilAFilterIsOn()
    {
        var doc = Render(out _, TableSpec(0));
        var screen = Screen(doc, "My Requests");

        var clear = screen.QuerySelector(".toolbar [data-poc-clear='#my-requests-reqs']")!;
        Assert.True(clear.HasAttribute("hidden"));
        Assert.True(clear.HasAttribute("data-no-toast"));
        Assert.Equal("Clear filters", clear.TextContent);
        var chips = screen.QuerySelector(".filter-chips[data-chips-for='#my-requests-reqs']")!;
        Assert.True(chips.HasAttribute("hidden"));
        Assert.Equal("Active filters", chips.GetAttribute("aria-label"));
    }

    [Fact]
    public void Render_ListDetail_UsesTheCompactPageOfEight()
    {
        var doc = Render(out _, WithScreen("""{ "screen": "My Requests", "blocks": [ { "type": "list-detail", "id": "split", "object": "Leave Request" } ] }"""));

        var table = Screen(doc, "My Requests").QuerySelector("table[data-page-size]")!;
        Assert.Equal("8", table.GetAttribute("data-page-size"));
    }

    // ---------------------------------------------------------------- validator

    private static PocSpecValidation Validate(string json) => PocSpecValidator.Validate(Model(), Spec(json));

    [Fact]
    public void Validator_AcceptsTheSampleSpec()
    {
        var result = Validate(Data);

        Assert.True(result.Ok, result.ToText());
    }

    [Theory]
    [InlineData("""{ "screens": [ { "screen": "Payroll" } ] }""", "Screen 'Payroll' is not in the design")]
    [InlineData("""{ "data": { "Vehicle": [] } }""", "object 'Vehicle' is not in the design")]
    [InlineData("""{ "data": { "Leave Request": [ { "Request ID": "LR-1", "Colour": "red" } ] } }""", "field 'Colour' is not a field of Leave Request")]
    [InlineData("""{ "data": { "Leave Request": [ { "Request ID": "LR-1", "Status": "Pending" } ] } }""", "is not one of")]
    [InlineData("""{ "data": { "Leave Request": [ { "Request ID": "LR-1", "Start Date": "03/12/2026" } ] } }""", "must be a date written yyyy-MM-dd")]
    [InlineData("""{ "data": { "Leave Request": [ { "Request ID": "LR-1", "Days": "two" } ] } }""", "must be a number")]
    [InlineData("""{ "data": { "Leave Request": [ { "Request ID": "LR-1" }, { "Request ID": "LR-1" } ] } }""", "is used by two records")]
    [InlineData("""{ "screens": [ { "screen": "Overview", "blocks": [ { "type": "carousel" } ] } ] }""", "type 'carousel' is unknown")]
    [InlineData("""{ "screens": [ { "screen": "Overview", "blocks": [ { "type": "custom", "html": "<div>x</div>" } ] } ] }""", "needs a 'reason'")]
    [InlineData("""{ "screens": [ { "screen": "Overview", "blocks": [ { "type": "chart", "object": "Leave Request", "groupBy": "Colour" } ] } ] }""", "groupBy 'Colour'")]
    [InlineData("""{ "screens": [ { "screen": "Overview", "blocks": [ { "type": "kpis", "items": [ { "label": "x", "object": "Leave Request", "aggregate": "sum" } ] } ] } ] }""", "needs a number or money 'field'")]
    public void Validator_RejectsWhatTheDesignDoesNotHave(string json, string expected)
    {
        var result = Validate(json);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void Validator_WarnsWhenNoRecordIsInTheStateAWhenActionNeeds()
    {
        var result = Validate("""
            { "data": { "Leave Type": [ { "Name": "Annual", "Status": "Active" } ],
                        "Leave Request": [ { "Request ID": "LR-0001", "Title": "x", "Leave Type": "Annual", "Days": 1, "Start Date": "2026-01-01", "Status": "Approved" } ] } }
            """);

        Assert.True(result.Ok, result.ToText());
        Assert.Contains(result.Warnings, w => w.Contains("'Submit' on 'My Requests' never shows", StringComparison.Ordinal));
    }

    [Fact]
    public void Validator_WarnsOnAReferenceThatMatchesNoRecord()
    {
        var result = Validate("""
            { "data": { "Leave Type": [ { "Name": "Annual", "Status": "Active" } ],
                        "Leave Request": [ { "Request ID": "LR-0001", "Title": "x", "Leave Type": "Maternity", "Days": 1, "Start Date": "2026-01-01", "Status": "Draft" } ] } }
            """);

        Assert.Contains(result.Warnings, w => w.Contains("'Maternity' matches no Leave Type", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- store

    [Fact]
    public void Store_ParsesAFencedReply_WithCommentsAndTrailingCommas()
    {
        var spec = PocSpecStore.Parse("```json\n{ \"appName\": \"Leave Desk\", // tên\n \"screens\": [], }\n```", out var error);

        Assert.Null(error);
        Assert.Equal("Leave Desk", spec!.AppName);
    }

    [Fact]
    public void Store_ReportsBrokenJson_InsteadOfThrowing()
    {
        Assert.Null(PocSpecStore.Parse("{ \"screens\": [ ", out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    // ---------------------------------------------------------------- tool

    private readonly string _root = Path.Combine(Path.GetTempPath(), "poc-spec-tests-" + Guid.NewGuid().ToString("N"));

    private (PocTools Tools, string Mockup) NewTools()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AgentWorkspace:RootPath"] = _root,
                ["Poc:VisualCheck:Enabled"] = "false"
            })
            .Build();
        var workspace = new WorkspaceTools(configuration, new WorkspacePathResolver(configuration));
        var tools = new PocTools(workspace, new SkippedRuntime(),
            new PocVisualReviewer(null!, null!, null!, configuration, NullLogger<PocVisualReviewer>.Instance));
        workspace.SetWorkspacePath(Path.Combine(_root, "ws"));
        var mockup = workspace.GetSafeFullPath(PocTemplate.MockupRelativePath);
        Assert.True(PocDemoSeeder.SeedAsync(PocDemoSeeder.ShellDirectory(RepoRoot()), Path.GetDirectoryName(mockup)!).GetAwaiter().GetResult());
        return (tools, mockup);
    }

    [Fact]
    public async Task Seed_RendersTheSkeleton_AndSwitchesTheDemoToSpecMode()
    {
        var (tools, mockup) = NewTools();
        tools.SetPocBlueprint(Blueprint());

        Assert.False(tools.IsScreenSpecMode);
        Assert.True(await tools.SeedPocScreensAsync("Leave Desk"));

        Assert.True(tools.IsScreenSpecMode);
        var content = PocTemplate.GetContentBody(await File.ReadAllTextAsync(mockup));
        Assert.Contains("data-view=\"Approval Queue\"", content);
        Assert.Contains("data-poc-action=\"T-1\"", content);
    }

    [Fact]
    public async Task Seed_WithoutAUsableDesign_LeavesTheHtmlFormat()
    {
        var (tools, _) = NewTools();
        tools.SetPocBlueprint(new UxBlueprint());

        Assert.False(await tools.SeedPocScreensAsync("Leave Desk"));
        Assert.False(tools.IsScreenSpecMode);
    }

    [Fact]
    public async Task InSpecMode_TheHtmlContentToolsRefuse_AndPointToPatchPocScreens()
    {
        var (tools, mockup) = NewTools();
        tools.SetPocBlueprint(Blueprint());
        await tools.SeedPocScreensAsync("Leave Desk");
        var before = await File.ReadAllTextAsync(mockup);

        var set = await tools.SetPocContent("<section class=\"page-view active\" data-view=\"X\"></section>", "X", "Home", default);
        var append = await tools.AppendPocContent("<section class=\"page-view\" data-view=\"Y\"></section>");
        var fix = await tools.FixPocAndAudit([], appendContent: "<section class=\"page-view\" data-view=\"Z\"></section>");

        Assert.All(new[] { set, append, fix }, reply => Assert.Contains("PatchPocScreens", reply));
        Assert.Equal(before, await File.ReadAllTextAsync(mockup));
    }

    [Fact]
    public async Task PatchPocScreens_ReplacesOnlyTheNamedScreensAndObjects_AndRebuildsTheDemo()
    {
        var (tools, mockup) = NewTools();
        tools.SetPocBlueprint(Blueprint());
        Assert.StartsWith("Screen spec saved", await tools.SetPocScreens(Data));

        var reply = await tools.PatchPocScreens(
            screens: """[ { "screen": "My Requests", "subtitle": "Requests you created" } ]""",
            data: """{ "Leave Type": [ { "Name": "Annual", "Status": "Active" }, { "Name": "Sick", "Status": "Active" }, { "Name": "Unpaid", "Status": "Active" } ] }""");

        Assert.StartsWith("Screen spec saved", reply);
        var spec = PocSpecStore.Parse(await tools.GetPocScreens(), out _)!;
        Assert.Equal(new[] { "Overview", "My Requests" }, spec.Screens.Select(s => s.Screen)); // Overview giữ nguyên
        Assert.Equal(5, spec.Data["Leave Request"].Count);                                    // đối tượng không gửi thì giữ nguyên
        Assert.All(spec.Data["Leave Type"], r => Assert.Equal("Active", r["Status"].GetString()));
        Assert.Contains("Requests you created", PocTemplate.GetContentBody(await File.ReadAllTextAsync(mockup)));
    }

    [Fact]
    public async Task SetPocScreens_WithErrors_WritesNothing()
    {
        var (tools, mockup) = NewTools();
        tools.SetPocBlueprint(Blueprint());
        var before = await File.ReadAllTextAsync(mockup);

        var reply = await tools.SetPocScreens("""{ "screens": [ { "screen": "Payroll" } ] }""");

        Assert.StartsWith("ERRORS", reply);
        Assert.False(tools.IsScreenSpecMode);
        Assert.Equal(before, await File.ReadAllTextAsync(mockup));
    }

    [Fact]
    public async Task DropPocScreens_ReturnsTheDemoToTheHtmlFormat()
    {
        var (tools, _) = NewTools();
        tools.SetPocBlueprint(Blueprint());
        await tools.SeedPocScreensAsync("Leave Desk");

        tools.DropPocScreens();

        Assert.False(tools.IsScreenSpecMode);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ICOGenerator.csproj")))
                return dir.FullName;
        }

        throw new DirectoryNotFoundException("Không tìm thấy repo root từ " + AppContext.BaseDirectory);
    }

    private sealed class SkippedRuntime : IPocRuntimeChecker
    {
        public Task<PocRuntimeReport> CheckAsync(string pocHtmlPath, bool captureScreenshots = false,
            IReadOnlyList<UatScenario>? uatScenarios = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(PocRuntimeReport.Skipped("tắt trong test"));
    }
}
