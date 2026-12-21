using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Poc;
using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Requirements.Ux;
using Xunit;

namespace ICOGenerator.Tests.Requirements;

// Dạng màn THƯ VIỆN (`library`) xuyên suốt pipeline: lượt danh mục giữ cờ tài liệu, lint đòi người chỉ đọc có
// chỗ đọc riêng và chỗ đó không chở việc của người làm, builder đặt việc đọc mồ côi về thư viện, spec §6c mang
// dạng màn tới PocSpec, và audit POC bắt một thư viện bị dựng thành bảng. Ca gốc: JD Library — "mọi nhân viên
// xem được các JD đang active" thành một tab trên bảng quản trị JD của HR.
public class UxLibraryPatternTests
{
    private static UxBlueprint PolicyApp(params UxScreen[] screens)
    {
        var bp = new UxBlueprint
        {
            Objects = { new UxObject { Name = "Policy", States = { "Draft", "Published" }, FieldCount = 6, IsDocument = true } },
            Tasks =
            {
                new UxTask { Id = "T-01", Name = "Soạn chính sách", Object = "Policy", Kind = UxTaskKind.Create, Actors = { "HR" } },
                new UxTask { Id = "T-02", Name = "Phát hành chính sách", Object = "Policy", Kind = UxTaskKind.Transition, Actors = { "HR" }, FromState = "Draft", ToState = "Published" },
                new UxTask { Id = "T-03", Name = "Nhân viên tra cứu chính sách đang hiệu lực", Object = "Policy", Kind = UxTaskKind.Browse, Actors = { "Nhân viên" } },
                new UxTask { Id = "T-04", Name = "Đọc một chính sách", Object = "Policy", Kind = UxTaskKind.View, Actors = { "Nhân viên" } }
            }
        };
        bp.Screens.AddRange(screens);
        foreach (var role in new[] { "HR", "Nhân viên" })
        {
            bp.Navigation.Add(new UxNavigation
            {
                Role = role,
                Items = screens.Where(s => s.Entry == UxEntry.Nav && s.Audience.Contains(role))
                    .Select(s => new UxNavItem { Label = s.Name, Screen = s.Name }).ToList()
            });
        }
        return bp;
    }

    private static UxScreen Screen(string name, string pattern, string[] audience, params UxAction[] actions)
        => new() { Name = name, Pattern = pattern, Object = "Policy", Audience = audience.ToList(), Actions = actions.ToList() };

    private static UxAction A(string task, string label, string placement, string prominence = UxProminence.Secondary)
        => new() { Task = task, Label = label, Placement = placement, Prominence = prominence };

    private static UxScreen Workbench(params string[] audience) => Screen("Policy List", UxPattern.List, audience,
        A("T-01", "Create Policy", UxPlacement.Toolbar, UxProminence.Primary),
        A("T-02", "Publish Policy", UxPlacement.Row, UxProminence.Primary));

    private static UxScreen Library(params UxAction[] extra) => Screen("Policy Library", UxPattern.Library, new[] { "Nhân viên" },
        new[] { A("T-03", "Search Policies", UxPlacement.Filter), A("T-04", "Read Policy", UxPlacement.Row, UxProminence.Primary) }.Concat(extra).ToArray());

    private static HashSet<string> ErrorCodes(UxBlueprint bp)
        => UxBlueprintLint.Errors(UxBlueprintLint.Check(bp, null)).Select(f => f.Code).ToHashSet();

    // ── lint ────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Lint_ReaderPutOnTheWorkbench_IsAnError()
    {
        var workbench = Workbench("HR", "Nhân viên");
        workbench.Actions.Add(A("T-03", "Active Policies", UxPlacement.Filter));
        workbench.Actions.Add(A("T-04", "View Policy", UxPlacement.Row));

        var findings = UxBlueprintLint.Check(PolicyApp(workbench), null);

        var error = Assert.Single(UxBlueprintLint.Errors(findings), f => f.Code == UxLintCode.ReaderOnWorkbench);
        Assert.Equal("Nhân viên", error.Subject);
    }

    [Fact]
    public void Lint_LibraryBesideTheWorkbench_IsClean_AndNotADuplicateHome()
    {
        var codes = ErrorCodes(PolicyApp(Workbench("HR"), Library()));

        Assert.Empty(codes);
    }

    [Fact]
    public void Lint_LibraryCarryingAWriteTask_IsAnError()
    {
        var codes = ErrorCodes(PolicyApp(Workbench("HR"), Library(A("T-02", "Publish Policy", UxPlacement.Row))));

        Assert.Contains(UxLintCode.LibraryWithEdits, codes);
    }

    // Người vừa đọc vừa làm (HR soạn + tra cứu) không phải người đọc: chỗ của họ là màn làm việc.
    [Fact]
    public void Lint_RoleThatAlsoWrites_IsNotAReader()
    {
        var tasks = new List<UxTask>
        {
            new() { Id = "T-01", Object = "Policy", Kind = UxTaskKind.Create, Actors = { "HR" } },
            new() { Id = "T-02", Object = "Policy", Kind = UxTaskKind.Browse, Actors = { "HR", "Nhân viên", "Hệ thống" } }
        };

        Assert.Equal(new[] { "Nhân viên" }, UxBlueprintLint.ReadersOf(tasks));
    }

    // Đối tượng là GIAO DỊCH (không phải tài liệu): người chỉ xem vẫn ở chung màn danh sách — luật một-nhà giữ nguyên.
    [Fact]
    public void Lint_ReadOnlyRoleOnATransaction_NeedsNoLibrary()
    {
        var workbench = Workbench("HR", "Nhân viên");
        workbench.Actions.Add(A("T-03", "My Policies", UxPlacement.Filter));
        workbench.Actions.Add(A("T-04", "View Policy", UxPlacement.Row));
        var bp = PolicyApp(workbench);
        bp.Objects[0].IsDocument = false;

        Assert.DoesNotContain(UxLintCode.ReaderOnWorkbench, ErrorCodes(bp));
    }

    // Trang đọc dài (drilldown) mở từ thẻ của thư viện là có đường vào, dù đối tượng không có màn nhà nào.
    [Fact]
    public void Lint_DetailOpenedFromALibraryOnly_IsReachable()
    {
        var reader = new UxScreen
        {
            Name = "Policy Reader", Pattern = UxPattern.Detail, Object = "Policy", Entry = UxEntry.Drilldown,
            Audience = { "Nhân viên" }, Actions = { A("T-04", "Download PDF", UxPlacement.DetailHeader) }
        };
        var bp = PolicyApp(Library(), reader);
        bp.Tasks.RemoveAll(t => t.Actors.Contains("HR"));

        Assert.DoesNotContain(UxLintCode.Unreachable, ErrorCodes(bp));
    }

    [Fact]
    public void Lint_LibraryWithOnlyASearch_IsNotAThinScreen()
    {
        var library = Screen("Policy Library", UxPattern.Library, new[] { "Nhân viên" }, A("T-03", "Search Policies", UxPlacement.Filter));
        var findings = UxBlueprintLint.Check(PolicyApp(Workbench("HR"), library), null);

        Assert.DoesNotContain(findings, f => f.Code == UxLintCode.ThinScreen && f.Subject == "Policy Library");
    }

    // ── builder ─────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("library")]
    [InlineData("Library")]
    public void NormalizePattern_RecognisesTheLibrary(string raw)
        => Assert.Equal(UxPattern.Library, UxBlueprintBuilder.NormalizePattern(raw));

    // Lưới thẻ để duyệt/mua là gallery (màn nhà chở hành động), không còn bị ép về thư viện chỉ đọc — ép như vậy
    // làm màn của người mua mất nút «Hold Item» (luật library-with-edits) hoặc rơi về list. "catalog" là danh mục.
    [Theory]
    [InlineData("gallery")]
    [InlineData("Gallery")]
    [InlineData("card_grid")]
    [InlineData("storefront")]
    [InlineData("marketplace")]
    public void NormalizePattern_RecognisesTheGallery(string raw)
        => Assert.Equal(UxPattern.Gallery, UxBlueprintBuilder.NormalizePattern(raw));

    // Vòng vá: việc ĐỌC mồ côi của người đọc về thư viện của họ; việc GHI mồ côi về màn làm việc, không bao giờ
    // về thư viện.
    [Fact]
    public void Repair_PlacesOrphanReadTasksOnTheLibrary_AndWriteTasksOnTheWorkbench()
    {
        var workbench = Workbench("HR");
        workbench.Actions.RemoveAll(a => a.Task == "T-02");
        var library = Screen("Policy Library", UxPattern.Library, new[] { "Nhân viên" }, A("T-03", "Search Policies", UxPlacement.Filter));
        var bp = PolicyApp(workbench, library);

        UxBlueprintBuilder.Repair(bp, new[] { "HR", "Nhân viên" });

        Assert.Equal("Policy Library", UxBlueprintBuilder.HomeOf(bp, "T-04")?.Name);
        Assert.Equal("Policy List", UxBlueprintBuilder.HomeOf(bp, "T-02")?.Name);
    }

    // ── lượt danh mục ───────────────────────────────────────────────────────────────────────────────

    // Lượt "chỉ bổ sung" nêu lại một đối tượng cũ CHỈ để gắn cờ tài liệu: cờ được cộng vào, phần còn lại giữ nguyên.
    [Fact]
    public void Inventory_KeepsTheDocumentFlag_WhenAnExistingObjectIsRestated()
    {
        var current = new UxBlueprint
        {
            Objects = { new UxObject { Name = "Policy", States = { "Draft", "Published" }, FieldCount = 6 } }
        };
        var draft = new UxInventoryDraft { Objects = { new UxObject { Name = "Policy", IsDocument = true } } };

        var (objects, _) = UxInventoryBuilder.Build(current, draft, null, null);

        var policy = Assert.Single(objects);
        Assert.True(policy.IsDocument);
        Assert.Equal(6, policy.FieldCount);
        Assert.Equal(new[] { "Draft", "Published" }, policy.States);
    }

    // Cùng bộ tác vụ mà đối tượng vừa thành tài liệu ⇒ thiết kế khác (thư viện cho người đọc) ⇒ phải thiết kế lại.
    [Fact]
    public void SameInventory_IsFalse_WhenAnObjectBecomesADocument()
    {
        var task = new UxTask { Id = "T-01", Object = "Policy", Kind = UxTaskKind.Browse, Actors = { "Nhân viên" }, Placed = true };
        var current = new UxBlueprint { Objects = { new UxObject { Name = "Policy" } }, Tasks = { task } };
        var inventory = new UxBlueprint { Objects = { new UxObject { Name = "Policy", IsDocument = true } }, Tasks = { task } };

        Assert.False(UxDesignService.SameInventory(current, inventory));
        Assert.True(UxDesignService.SameInventory(inventory, inventory));
    }

    // ── spec §6c → PocSpec → audit POC ──────────────────────────────────────────────────────────────

    private const string Spec = """
        # AI Design Spec
        ## 6. Screens To Generate
        ### 6.1. Policy List
        - bảng chính sách
        ### 6.2. Policy Library
        - thư viện tra cứu
        ## 7. UI/UX Direction
        - sidebar trái
        """;

    private static PocSpec LibrarySpec()
        => PocSpec.Parse(UxSpecSections.Apply(Spec, UxBlueprintBuilder.Serialize(PolicyApp(Workbench("HR"), Library()))));

    [Fact]
    public void PocSpec_ReadsThePatternOfEveryBlueprintScreen()
    {
        var spec = LibrarySpec();

        Assert.Contains(spec.Patterns, p => p.Screen == "Policy Library" && p.Pattern == UxPattern.Library);
        Assert.Contains(spec.Patterns, p => p.Screen == "Policy List" && p.Pattern == UxPattern.List);
        Assert.Equal(new[] { "Policy List", "Policy Library" }, spec.Screens);
    }

    [Fact]
    public void PocAudit_LibraryBuiltAsATable_IsAnIssue()
    {
        var html = PocDoc("""
            <section class="page-view active" data-view="Policy List">Create Policy Publish Policy</section>
            <section class="page-view" data-view="Policy Library">Search Policies Read Policy
              <div class="table-responsive"><table class="table"><tbody></tbody></table></div></section>
            """);

        var outcome = PocAudit.RunDetailed(html, LibrarySpec());

        Assert.Contains(outcome.Issues, i => i.Contains("'Policy Library' is a library", StringComparison.Ordinal));
    }

    [Fact]
    public void PocAudit_LibraryBuiltFromTheShellBlock_HasNoLibraryFinding()
    {
        var html = PocDoc("""
            <section class="page-view active" data-view="Policy List">Create Policy Publish Policy</section>
            <section class="page-view" data-view="Policy Library">
              <div class="library"><aside class="lib-facets"><div class="facet-tree" id="libTree"></div></aside>
              <div class="lib-main"><div class="lib-bar"><div class="search-box"><input class="form-control" type="search" placeholder="Search Policies"></div></div>
              <div class="lib-grid" id="libGrid"></div></div></div>
            </section>
            """, "function card(p){ return '<button type=\"button\" class=\"lib-card\">' + p.title + '<span class=\"lib-card-link\">Read Policy</span></button>'; }");

        var outcome = PocAudit.RunDetailed(html, LibrarySpec());

        Assert.DoesNotContain(outcome.Issues, i => i.Contains("Policy Library", StringComparison.Ordinal));
        Assert.DoesNotContain(outcome.Report.Split('\n'), l => l.Contains("Library screen 'Policy Library'", StringComparison.Ordinal));
    }

    private static string PocDoc(string content, string script = "var state = 1;")
    {
        var doc =
            "<html><body>\n<aside class=\"sidebar\">\n<nav class=\"sidebar-nav\">\n" +
            "<div class=\"nav-item\" title=\"Policy List\"><span class=\"nav-label\">Policy List</span></div>\n" +
            "<div class=\"nav-item\" title=\"Policy Library\"><span class=\"nav-label\">Policy Library</span></div>\n" +
            "</nav>\n</aside>\n" +
            PocTemplate.StartMarker + "\n" + content + "\n" + PocTemplate.EndMarker + "\n" +
            "    " + PocTemplate.ScriptStartMarker + "\n    <script>\n    " + PocTemplate.ScriptPlaceholder + "\n    </script>\n    " + PocTemplate.ScriptEndMarker + "\n" +
            "</body></html>";
        return PocTemplate.ReplaceScript(doc, script)!;
    }
}
