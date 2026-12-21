using System.Text.Json;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Poc.Handoff;
using ICOGenerator.Services.Poc.Spec;
using Xunit;

namespace ICOGenerator.Tests.Poc;

/// <summary>
/// Khối <c>widget</c> — widget tương tác tự viết có kiểm soát: luật code/CSS (<see cref="PocWidgetCode"/>), cách dựng
/// (khung cô lập đọc đặc tả từ <c>data-widget</c>, thanh chọn với hành động trên dòng), câu nhắc khi lạm dụng, và gói
/// bàn giao nêu riêng phần tự viết kèm mã nguồn.
/// </summary>
public sealed class PocWidgetBlockTests
{
    internal static UxBlueprint Blueprint()
    {
        var seat = new UxObject
        {
            Name = "Seat",
            States = { "Free", "Held", "Taken" },
            Fields =
            {
                new UxField { Name = "Seat No", Required = true, Unique = true },
                new UxField { Name = "Row", Type = UxFieldType.Number, Required = true },
                new UxField { Name = "Col", Type = UxFieldType.Number, Required = true },
                new UxField { Name = "Status", Type = UxFieldType.Enum, Options = { "Free", "Held", "Taken" } }
            }
        };
        var room = new UxObject
        {
            Name = "Room", IsCatalog = true,
            Fields = { new UxField { Name = "Name", Required = true, Unique = true } }
        };
        return new UxBlueprint
        {
            Objects = { seat, room },
            Tasks =
            {
                new UxTask { Id = "T-1", Name = "Hold seat", Object = "Seat", Kind = UxTaskKind.Transition, FromState = "Free", ToState = "Held" },
                new UxTask { Id = "T-2", Name = "Manage rooms", Object = "Room", Kind = UxTaskKind.Configure }
            },
            Screens =
            {
                new UxScreen
                {
                    Id = "S-1", Name = "Seating", Pattern = UxPattern.Dashboard, Object = "Seat", Audience = { "Usher" },
                    Actions = { new UxAction { Task = "T-1", Label = "Hold", Placement = UxPlacement.Row, WhenState = "Free" } }
                },
                new UxScreen { Id = "S-2", Name = "Rooms", Pattern = UxPattern.MasterData, Object = "Room", Audience = { "Usher" } }
            },
            Navigation =
            {
                new UxNavigation
                {
                    Role = "Usher",
                    Items = { new UxNavItem { Label = "Seating", Screen = "Seating" }, new UxNavItem { Label = "Rooms", Screen = "Rooms" } }
                }
            }
        };
    }

    internal const string Data = """
        {
          "Seat": [
            { "Seat No": "A1", "Row": 0, "Col": 0, "Status": "Free" },
            { "Seat No": "A2", "Row": 0, "Col": 1, "Status": "Held" },
            { "Seat No": "B1", "Row": 1, "Col": 0, "Status": "Taken" } ],
          "Room": [ { "Name": "Hall A" } ]
        }
        """;

    // Ví dụ trong prompt là hợp đồng với agent: lấy đúng dòng đó để nó luôn qua validator và dựng được.
    private const string SeatMapExample = "- Ví dụ sơ đồ (khung cố định): `{ \"type\": \"widget\"";
    private const string CardGridExample = "- Ví dụ thẻ tự viết làm nội dung chính (`fit`; lưới thẻ thông thường thì dùng khối `gallery`): `{ \"type\": \"widget\"";

    private static string PromptExample(string prefix = SeatMapExample)
    {
        var prompt = File.ReadAllText(Path.Combine(RepoRoot(), "Prompts", "Developer", "poc-preview-spec.v1.md"));
        var line = prompt.Split('\n').Single(l => l.StartsWith(prefix, StringComparison.Ordinal));
        var start = line.IndexOf('{');
        return line[start..line.LastIndexOf('`')];
    }

    private const string Script = "api.empty('Nothing yet.');";

    private static string Widget(string extra = "", string script = Script) =>
        "{ \"type\": \"widget\", \"id\": \"w\", \"reason\": \"Seats are picked on the floor plan.\", \"script\": " +
        JsonSerializer.Serialize(script) + extra + " }";

    private static PocScreenSpec Spec(params string[] blocks) =>
        PocSpecStore.Parse("{ \"schemaVersion\": 1, \"appName\": \"Venue\", \"data\": " + Data +
                           ", \"screens\": [ { \"screen\": \"Seating\", \"blocks\": [ " + string.Join(", ", blocks) + " ] } ] }", out var error)
        ?? throw new InvalidOperationException(error);

    private static PocSpecModel Model() => new(Blueprint());

    private static PocSpecValidation Validate(params string[] blocks) => PocSpecValidator.Validate(Model(), Spec(blocks));

    private static (PocSpecRendering Rendering, IDocument Doc) Render(params string[] blocks)
    {
        var spec = Spec(blocks);
        var check = PocSpecValidator.Validate(Model(), spec);
        Assert.True(check.Ok, check.ToText());
        var rendering = PocSpecRenderer.Render(Model(), spec);
        return (rendering, new HtmlParser().ParseDocument("<!doctype html><html><body>" + rendering.Content + "</body></html>"));
    }

    private static List<string> Problems(string script) => PocWidgetCode.ScriptProblems(script, "W");

    // ---------------------------------------------------------------- ví dụ của prompt

    [Fact]
    public void PromptExample_Validates_Renders_AndIsHandedOffWithItsSource()
    {
        var example = PromptExample();
        var check = Validate(example);
        Assert.True(check.Errors.Count == 0, check.ToText());

        var (rendering, doc) = Render(example);
        var host = doc.QuerySelector(".poc-widget[data-widget]")!;
        Assert.Equal("seating-seat-map", host.Id); // id của khối mang tiền tố màn
        Assert.Equal("Seat", host.GetAttribute("data-poc-object"));

        var handoff = PocUiSpecWriter.Write(new PocUiSpecInput(Model(), Spec(example), rendering, "P", "1", null, new DateTime(2026, 1, 1)));
        Assert.Contains("## Hand-built parts", handoff);
        Assert.Contains("HAND-BUILT WIDGET", handoff);
        Assert.Contains("api.records('Seat')", handoff);
    }

    // Ví dụ lưới thẻ dùng đối tượng Listing (không có trong bản thiết kế của test) nên không dựng được ở đây — nhưng
    // code và CSS của nó phải qua đúng luật mà validator áp cho mọi widget, và nó dạy chế độ fit + api.action.
    [Fact]
    public void CardGridPromptExample_PassesTheWidgetRules_AndTeachesFitAndActions()
    {
        var block = JsonDocument.Parse(PromptExample(CardGridExample)).RootElement;
        Assert.True(block.GetProperty("fit").GetBoolean());
        var script = block.GetProperty("script").GetString()!;
        Assert.Empty(PocWidgetCode.ScriptProblems(script, "W"));
        Assert.Empty(PocWidgetCode.StyleProblems(block.GetProperty("style").GetString()!, "W"));
        Assert.Contains("api.actions(r.id)", script);
        Assert.Contains("api.action(a.task, r.id)", script);
    }

    // Token sai tên không bị luật CSS bắt (vẫn là var(--…)) mà chỉ ra một màu rỗng trong khung — nên mọi token mà
    // ví dụ của prompt dùng phải có thật trong hệ thiết kế, không thì agent chép theo một tên không tồn tại.
    [Theory]
    [InlineData(SeatMapExample)]
    [InlineData(CardGridExample)]
    public void PromptExamples_UseOnlyTokensOfTheDesignSystem(string prefix)
    {
        var tokens = File.ReadAllText(Path.Combine(RepoRoot(), "Prompts", "Design", "poc-shell", "styles", "tokens.css"));
        var example = PromptExample(prefix);
        var used = System.Text.RegularExpressions.Regex.Matches(example, @"var\((--[a-z0-9-]+)\)|token\('(--[a-z0-9-]+)'\)")
            .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Distinct().ToList();
        Assert.NotEmpty(used);
        Assert.All(used, t => Assert.True(tokens.Contains(t + ":", StringComparison.Ordinal), $"{t} is not a design token"));
    }

    // ---------------------------------------------------------------- luật code

    [Theory]
    [InlineData("fetch('/x');", "fetch")]
    [InlineData("var x = new XMLHttpRequest();", "XMLHttpRequest")]
    [InlineData("new WebSocket('x');", "WebSocket")]
    [InlineData("import('x');", "import")]
    [InlineData("navigator.sendBeacon('x');", "navigator")]
    [InlineData("eval('1');", "eval")]
    [InlineData("var f = Function('return 1');", "Function")]
    [InlineData("window.foo = 1;", "window")]
    [InlineData("document.body.append(root);", "document")]
    [InlineData("localStorage.setItem('a', 'b');", "localStorage")]
    [InlineData("location.href;", "location")]
    [InlineData("root.innerHTML = '<b>x</b>';", "innerHTML")]
    [InlineData("root.insertAdjacentHTML('beforeend', 'x');", "insertAdjacentHTML")]
    [InlineData("var d = root.ownerDocument;", "ownerDocument")]
    [InlineData("var c = root.ownerDocument.cookie;", "cookie")]
    public void Script_ReportsWhatTheFrameBlocks(string script, string name)
    {
        var problems = Problems(script);
        Assert.Contains(problems, p => p.Contains($"'{name}'", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("api.empty('Open the window seat first.');")]                     // chữ trong chuỗi
    [InlineData("// document the layout\napi.empty('x');")]                      // chú thích dòng
    [InlineData("/* fetch nothing: window */ api.empty('x');")]                  // chú thích khối
    [InlineData("api.records('Seat').forEach(function (r) { api.el('span', { text: r.location }, root); });")] // trường dữ liệu
    [InlineData("var all = [...api.records('Seat')]; api.empty(String(all.length));")]                        // spread không phải thuộc tính
    [InlineData("var re = /['\"]window/g; api.empty(String(re.test('x')));")]  // regex có dấu nháy
    [InlineData("var label = `Seats: ${api.records('Seat').length}`; api.empty(label);")]
    public void Script_LeavesWordsInTextAndDataFieldsAlone(string script) =>
        Assert.Empty(Problems(script));

    [Fact]
    public void Script_SeesCodeInsideTemplateExpressions_AndTextInsideTemplates()
    {
        Assert.Contains(Problems("api.empty(`Title: ${document.title}`);"), p => p.Contains("'document'", StringComparison.Ordinal));
        Assert.Contains(Problems("api.empty(`color #ff0000`);"), p => p.Contains("raw colours", StringComparison.Ordinal));
        Assert.Contains(Problems("api.empty(`a ${'b' + `c ${'#fff'}`} d`);"), p => p.Contains("'#fff'", StringComparison.Ordinal));
    }

    [Fact]
    public void Script_RejectsRawColoursAndWebAddresses_InStrings()
    {
        Assert.Contains(Problems("api.svg('rect', { fill: '#336699' }, root);"), p => p.Contains("api.token", StringComparison.Ordinal));
        Assert.Contains(Problems("api.svg('rect', { fill: 'rgb(1,2,3)' }, root);"), p => p.Contains("raw colours", StringComparison.Ordinal));
        Assert.Contains(Problems("api.el('img', { src: 'https://cdn.example.com/x.png' }, root);"), p => p.Contains("web address", StringComparison.Ordinal));
        Assert.Contains(Problems("api.el('img', { src: '//cdn.example.com/x.png' }, root);"), p => p.Contains("web address", StringComparison.Ordinal));
        Assert.Empty(Problems("api.svg('rect', { fill: api.token('--color-primary') }, root);"));
    }

    [Fact]
    public void Script_IsRequired_AndKeptShort()
    {
        Assert.Contains(Problems("  "), p => p.Contains("needs a 'script'", StringComparison.Ordinal));
        Assert.Contains(Problems("api.empty('x');" + new string(' ', PocWidgetCode.MaxScriptLength)), p => p.Contains("keep it under", StringComparison.Ordinal));
    }

    [Fact]
    public void Split_SeparatesCodeFromCommentsAndStrings()
    {
        var (code, strings) = PocWidgetCode.Split("var a = 'x\\'y'; // c\nvar b = \"z\" /* d */ + `t${a}u`; var r = /\\//;");
        Assert.DoesNotContain("x", code.Replace("var", string.Empty).Replace("/r/", string.Empty).Replace("r =", string.Empty));
        Assert.Contains("x'y", strings);
        Assert.Contains("z", strings);
        Assert.Contains("t", strings);
        Assert.Contains("u", strings);
        Assert.Contains("(a", code);           // biểu thức trong template là code
        Assert.DoesNotContain(" c", code);
        Assert.DoesNotContain(" d ", code);
    }

    // ---------------------------------------------------------------- luật CSS

    [Theory]
    [InlineData("rect { fill: #fff; }", "raw colours")]
    [InlineData("text { font-size: 12px; }", "font-size")]
    [InlineData("g { box-shadow: 0 1px 2px black; }", "box-shadow")]
    [InlineData("svg { background: url(x.png); }", "may not load anything")]
    [InlineData("@import 'x.css';", "may not load anything")]
    public void Style_ReportsWhatBreaksTheDesignSystem(string style, string expected) =>
        Assert.Contains(PocWidgetCode.StyleProblems(style, "W"), p => p.Contains(expected, StringComparison.Ordinal));

    [Fact]
    public void Style_UsingTokensOnly_Passes()
    {
        Assert.Empty(PocWidgetCode.StyleProblems("/* #fff in a note */ rect { fill: var(--color-surface); } text { font-size: var(--font-size-sm); z-index: 0; }", "W"));
        Assert.Empty(PocWidgetCode.StyleProblems(string.Empty, "W"));
    }

    // ---------------------------------------------------------------- validator

    [Fact]
    public void Validate_NeedsAReason_AndKnownObjects()
    {
        var noReason = Validate("{ \"type\": \"widget\", \"id\": \"w\", \"script\": \"api.empty('x');\" }");
        Assert.Contains(noReason.Errors, e => e.Contains("needs a 'reason'", StringComparison.Ordinal));

        var unknown = Validate(Widget(", \"objects\": [\"Ticket\"]"));
        Assert.Contains(unknown.Errors, e => e.Contains("'Ticket'", StringComparison.Ordinal));

        var badCode = Validate(Widget(script: "document.title = 'x';"));
        Assert.Contains(badCode.Errors, e => e.Contains("'document'", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_WarnsOnHeightOutOfRange_AndClampsIt()
    {
        var check = Validate(Widget(", \"height\": 5000"));
        Assert.True(check.Errors.Count == 0, check.ToText());
        Assert.Contains(check.Warnings, w => w.Contains("outside", StringComparison.Ordinal));
        Assert.Equal(PocWidgetCode.MaxHeight, PocWidgetCode.HeightOf(new PocBlock { Height = 5000 }));
        Assert.Equal(PocWidgetCode.DefaultHeight, PocWidgetCode.HeightOf(new PocBlock()));
        Assert.Equal(PocWidgetCode.MinHeight, PocWidgetCode.HeightOf(new PocBlock { Height = 20 }));
    }

    [Fact]
    public void Validate_WarnsOnce_WhenAPocHasTooManyWidgets()
    {
        var blocks = Enumerable.Range(1, PocWidgetCode.MaxPerPoc + 2)
            .Select(i => Widget().Replace("\"id\": \"w\"", $"\"id\": \"w{i}\"", StringComparison.Ordinal)).ToArray();
        var check = Validate(blocks);
        Assert.Single(check.Warnings, w => w.Contains("widgets", StringComparison.Ordinal) && w.Contains("by hand", StringComparison.Ordinal));

        var fine = Validate(blocks.Take(PocWidgetCode.MaxPerPoc).ToArray());
        Assert.DoesNotContain(fine.Warnings, w => w.Contains("by hand", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- dựng

    [Fact]
    public void Render_PutsTheSpecOnTheHost_WithEntitiesAndTheirFields()
    {
        var (rendering, doc) = Render(Widget(", \"object\": \"Seat\", \"objects\": [\"Room\", \"Seat\"], \"title\": \"Seat map\", \"height\": 420, \"style\": \"rect { fill: var(--color-surface); }\""));
        var host = doc.QuerySelector("#seating-w.poc-widget")!;
        Assert.Equal("Seats are picked on the floor plan.", host.GetAttribute("data-poc-widget"));
        Assert.Equal("seat", host.GetAttribute("data-poc-entity"));
        Assert.Equal("Seat map", doc.QuerySelector(".widget-card .widget-title")!.TextContent);

        var spec = JsonDocument.Parse(host.GetAttribute("data-widget")!).RootElement;
        Assert.Equal(420, spec.GetProperty("height").GetInt32());
        Assert.Equal("seat", spec.GetProperty("main").GetString());
        Assert.Equal(Script, spec.GetProperty("script").GetString());
        var entities = spec.GetProperty("entities");
        Assert.Equal(new[] { "seat", "room" }, entities.EnumerateObject().Select(p => p.Name).ToArray()); // không trùng
        var source = entities.GetProperty("seat").GetProperty("source");
        Assert.Equal("seatNo", source.GetProperty("key").GetString());
        Assert.Equal("status", source.GetProperty("status").GetString());

        // Chọn một ghế hiện nó ở thanh chọn với hành động trên dòng của màn.
        var bar = doc.QuerySelector(".viz-selection[data-viz-for='seating-w']")!;
        Assert.Contains("Hold", bar.TextContent);
        Assert.Contains(rendering.CustomBlocks, c => c.StartsWith("'Seating' widget #seating-w:", StringComparison.Ordinal));
        Assert.Contains(rendering.Hooks, h => h.Contains("runs isolated", StringComparison.Ordinal));
    }

    [Fact]
    public void Render_WithoutAnObject_HasNoSelectionBar_AndADefaultHeight()
    {
        var (_, doc) = Render(Widget());
        var host = doc.QuerySelector("#seating-w.poc-widget")!;
        Assert.Null(host.GetAttribute("data-poc-object"));
        var spec = JsonDocument.Parse(host.GetAttribute("data-widget")!).RootElement;
        Assert.Equal(PocWidgetCode.DefaultHeight, spec.GetProperty("height").GetInt32());
        Assert.Equal(JsonValueKind.Null, spec.GetProperty("main").ValueKind);
        Assert.Null(doc.QuerySelector(".widget-title"));
        Assert.Null(doc.QuerySelector(".viz-selection[data-viz-for='seating-w']"));
    }

    [Fact]
    public void Render_Fit_SitsOnThePage_AndTakesHeightAsAMinimum()
    {
        var (_, doc) = Render(Widget(", \"object\": \"Seat\", \"fit\": true, \"title\": \"Seats\""));
        var host = doc.QuerySelector("#seating-w.poc-widget.is-fit")!;
        Assert.Null(doc.QuerySelector(".widget-card")); // nội dung chính: không hộp lồng hộp
        Assert.Equal("Seats", doc.QuerySelector(".widget-fit .widget-title")!.TextContent);
        var spec = JsonDocument.Parse(host.GetAttribute("data-widget")!).RootElement;
        Assert.True(spec.GetProperty("fit").GetBoolean());
        Assert.Equal(PocWidgetCode.MinHeight, spec.GetProperty("height").GetInt32());
        Assert.NotNull(doc.QuerySelector(".viz-selection[data-viz-for='seating-w']"));

        Assert.Equal(300, PocWidgetCode.HeightOf(new PocBlock { Fit = true, Height = 300 }));
        Assert.Equal(PocWidgetCode.DefaultHeight, PocWidgetCode.HeightOf(new PocBlock()));
    }

    [Fact]
    public void Render_EscapesTheScriptInTheAttribute()
    {
        var script = "api.empty('</script><b>\"x\"</b>');";
        Assert.Empty(Problems(script));
        var (rendering, doc) = Render(Widget(script: script));
        Assert.DoesNotContain("</script><b>", rendering.Content);
        var spec = JsonDocument.Parse(doc.QuerySelector("#seating-w")!.GetAttribute("data-widget")!).RootElement;
        Assert.Equal(script, spec.GetProperty("script").GetString());
    }

    // ---------------------------------------------------------------- bàn giao

    [Fact]
    public void Handoff_ListsHandBuiltParts_AndQuotesTheWidgetSource()
    {
        var block = Widget(", \"object\": \"Seat\", \"style\": \"rect { fill: var(--color-surface); }\"");
        var (rendering, _) = Render(block);
        var handoff = PocUiSpecWriter.Write(new PocUiSpecInput(Model(), Spec(block), rendering, "P", "1", null, new DateTime(2026, 1, 1)));

        var table = handoff.IndexOf("## Hand-built parts", StringComparison.Ordinal);
        Assert.True(table >= 0 && table < handoff.IndexOf("## 1. Roles", StringComparison.Ordinal), "hand-built parts come first");
        Assert.Contains("| Seating | `seating-w` | interactive widget (code) | Seats are picked on the floor plan. |", handoff);
        Assert.Contains("HAND-BUILT WIDGET", handoff);
        Assert.Contains("Reads (sample data, read-only): Seat", handoff);
        Assert.Contains("Buttons drawn inside the widget run those same row actions (api.action)", handoff);
        Assert.Contains("```js\n" + Script + "\n```", handoff.Replace("\r\n", "\n"));
        Assert.Contains("```css\nrect { fill: var(--color-surface); }\n```", handoff.Replace("\r\n", "\n"));
    }

    [Fact]
    public void Handoff_WithoutHandBuiltParts_HasNoSuchSection()
    {
        var block = "{ \"type\": \"table\", \"id\": \"t\", \"object\": \"Seat\" }";
        var (rendering, _) = Render(block);
        var handoff = PocUiSpecWriter.Write(new PocUiSpecInput(Model(), Spec(block), rendering, "P", "1", null, new DateTime(2026, 1, 1)));
        Assert.DoesNotContain("Hand-built parts", handoff);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "ICOGenerator.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
