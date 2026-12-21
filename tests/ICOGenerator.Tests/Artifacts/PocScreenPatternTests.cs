using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Poc;
using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Requirements.Ux;
using Xunit;

namespace ICOGenerator.Tests.Artifacts;

// Cổng dạng màn của audit POC (PocAudit.CheckScreenPatterns): màn mà bản thiết kế UX cho một dạng có khối dựng
// sẵn trong shell (library, list-detail, wizard, calendar, tree, timeline, graph, master-data) phải chứa đúng khối đó — nếu không, model đã lùi về
// một bảng quản trị. Dạng màn đọc từ dòng "- Pattern: …" mà UxSpecSections chèn vào § 6c.
public class PocScreenPatternTests
{
    private static PocSpec SpecWith(string screen, string pattern) => PocSpec.Parse($"""
        # AI Design Spec
        ## 6. Screens To Generate
        ### 6.1. {screen}
        - màn hình
        ## 6c. UX Blueprint
        ### {screen}
        - Pattern: {pattern} · Object: Booking · Audience: FCM · Entry: nav
        """);

    private static string Doc(string screen, string inner)
    {
        var doc =
            "<html><body>\n<aside class=\"sidebar\">\n<nav class=\"sidebar-nav\">\n" +
            $"<div class=\"nav-item\" title=\"{screen}\"><span class=\"nav-label\">{screen}</span></div>\n" +
            "</nav>\n</aside>\n" +
            PocTemplate.StartMarker + "\n" +
            $"<section class=\"page-view active\" data-view=\"{screen}\"><h2>{screen}</h2>{inner}</section>\n" +
            PocTemplate.EndMarker + "\n" +
            "    " + PocTemplate.ScriptStartMarker + "\n    <script>\n    " + PocTemplate.ScriptPlaceholder + "\n    </script>\n    " + PocTemplate.ScriptEndMarker + "\n" +
            "</body></html>";
        return PocTemplate.ReplaceScript(doc, "var state = 1;")!;
    }

    private const string AdminTable = "<div class=\"table-responsive\"><table class=\"table\"><tbody><tr><td>B-1</td></tr></tbody></table></div>";

    public static TheoryData<string, string> Blocks => new()
    {
        { UxPattern.Gallery, "<div class=\"gallery\"><div class=\"gal-grid\"><article class=\"gal-card\" data-id=\"B-1\"></article></div></div>" },
        { UxPattern.Library, "<div class=\"library\"><aside class=\"lib-facets\"><div class=\"facet-tree\"></div></aside><div class=\"lib-main\"><div class=\"lib-bar\"><div class=\"search-box\"><input type=\"search\"></div></div><div class=\"lib-grid\"></div></div></div>" },
        { UxPattern.ListDetail, "<div class=\"split\"><div class=\"split-list\">" + AdminTable + "</div><aside class=\"split-detail\"></aside></div>" },
        { UxPattern.Wizard, "<div class=\"wizard\"><ol class=\"steps wizard-steps\"><li>A</li><li>B</li></ol><div class=\"wizard-panel\">a</div><div class=\"wizard-panel\">b</div><div class=\"wizard-foot\"></div></div>" },
        { UxPattern.Calendar, "<div class=\"calendar\" id=\"cal\"></div>" },
        { UxPattern.Tree, "<div class=\"org-chart\" id=\"units\"></div>" },
        { UxPattern.Timeline, "<div class=\"gantt\" id=\"plan\"></div>" },
        { UxPattern.Graph, "<div class=\"rel-graph\" id=\"deps\"></div>" },
        { UxPattern.MasterData, "<ul class=\"nav nav-tabs\" role=\"tablist\"><li class=\"nav-item\"><button class=\"nav-link active\" data-bs-toggle=\"tab\" type=\"button\">Skill</button></li></ul><div class=\"tab-content\"><div class=\"tab-pane active\">" + AdminTable + "</div></div>" }
    };

    [Theory]
    [MemberData(nameof(Blocks))]
    public void ScreenBuiltAsATable_IsAnIssue(string pattern, string _)
    {
        var outcome = PocAudit.RunDetailed(Doc("Booking Desk", AdminTable), SpecWith("Booking Desk", pattern));

        Assert.Contains(outcome.Issues, i => i.Contains($"'Booking Desk' is a {pattern}", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Blocks))]
    public void ScreenBuiltFromItsShellBlock_PassesTheGate(string pattern, string block)
    {
        var outcome = PocAudit.RunDetailed(Doc("Booking Desk", block), SpecWith("Booking Desk", pattern));

        Assert.DoesNotContain(outcome.Issues, i => i.Contains("'Booking Desk' is a", StringComparison.Ordinal));
    }

    // Nội dung chính là component tự viết cho đúng ý nghĩa của màn (lưới thẻ của một chợ thay cho list-detail): cổng
    // chặn việc LÙI về bảng quản trị, không chặn việc đi xa hơn khối dựng sẵn. Một widget khung cố định (sơ đồ nhỏ
    // đứng cạnh) thì không phải nội dung chính — màn vẫn phải có khối của dạng màn.
    [Theory]
    [MemberData(nameof(Blocks))]
    public void ScreenWhoseMainContentIsAFitWidget_PassesTheGate(string pattern, string _)
    {
        const string fit = "<div class=\"widget-fit\"><div class=\"poc-widget is-fit\" id=\"grid\" data-poc-widget=\"Buyers pick items as cards.\" data-widget=\"{}\"></div></div>";
        const string fixedSize = "<div class=\"card widget-card\"><div class=\"poc-widget\" id=\"map\" data-poc-widget=\"Floor plan.\" data-widget=\"{}\"></div></div>";

        var withFit = PocAudit.RunDetailed(Doc("Booking Desk", fit), SpecWith("Booking Desk", pattern));
        var withFixed = PocAudit.RunDetailed(Doc("Booking Desk", fixedSize + AdminTable), SpecWith("Booking Desk", pattern));

        Assert.DoesNotContain(withFit.Issues, i => i.Contains("'Booking Desk' is a", StringComparison.Ordinal));
        Assert.Contains(withFixed.Issues, i => i.Contains($"'Booking Desk' is a {pattern}", StringComparison.Ordinal));
    }

    // § 6c là điểm xuất phát: màn list-detail mà agent dựng thành lưới thẻ của shell (màn người mua của một chợ)
    // không bị đẩy ngược về bảng.
    [Fact]
    public void ListDetailScreenBuiltAsAGallery_PassesTheGate()
    {
        var gallery = "<div class=\"gallery\"><div class=\"gal-grid\"><article class=\"gal-card\" data-id=\"B-1\"></article></div></div>";

        var outcome = PocAudit.RunDetailed(Doc("Listing List", gallery), SpecWith("Listing List", UxPattern.ListDetail));

        Assert.DoesNotContain(outcome.Issues, i => i.Contains("'Listing List' is a", StringComparison.Ordinal));
    }

    // Một bước thì không phải wizard: khối phải có ít nhất hai .wizard-panel.
    [Fact]
    public void WizardWithASinglePanel_IsAnIssue()
    {
        var block = "<div class=\"wizard\"><div class=\"wizard-panel\">a</div></div>";

        var outcome = PocAudit.RunDetailed(Doc("New Booking", block), SpecWith("New Booking", UxPattern.Wizard));

        Assert.Contains(outcome.Issues, i => i.Contains("'New Booking' is a wizard", StringComparison.Ordinal));
    }

    // Dạng màn chưa ép khung tĩnh (dashboard, board, queue…) không bị cổng này kiểm — Visual QA lo.
    [Fact]
    public void PatternWithoutAPinnedBlock_IsNotChecked()
    {
        var outcome = PocAudit.RunDetailed(Doc("Booking Board", AdminTable), SpecWith("Booking Board", UxPattern.Board));

        Assert.DoesNotContain(outcome.Issues, i => i.Contains("'Booking Board' is a", StringComparison.Ordinal));
    }

    // ── tín hiệu cho màn lịch ở lượt danh mục ───────────────────────────────────────────────────────

    [Fact]
    public void Inventory_KeepsTheScheduledFlag_WhenAnExistingObjectIsRestated()
    {
        var current = new UxBlueprint { Objects = { new UxObject { Name = "Booking", States = { "Booked" }, FieldCount = 4 } } };
        var draft = new UxInventoryDraft { Objects = { new UxObject { Name = "Booking", IsScheduled = true } } };

        var (objects, _) = UxInventoryBuilder.Build(current, draft, null, null);

        var booking = Assert.Single(objects);
        Assert.True(booking.IsScheduled);
        Assert.Equal(4, booking.FieldCount);
    }

    [Fact]
    public void SameInventory_IsFalse_WhenAnObjectBecomesScheduled()
    {
        var task = new UxTask { Id = "T-01", Object = "Booking", Kind = UxTaskKind.Create, Actors = { "FCM" }, Placed = true };
        var current = new UxBlueprint { Objects = { new UxObject { Name = "Booking" } }, Tasks = { task } };
        var inventory = new UxBlueprint { Objects = { new UxObject { Name = "Booking", IsScheduled = true } }, Tasks = { task } };

        Assert.False(UxDesignService.SameInventory(current, inventory));
        Assert.True(UxDesignService.SameInventory(inventory, inventory));
    }

    [Fact]
    public void Inventory_KeepsTheStatedShape_AndFillsItOnlyWhenEmpty()
    {
        var current = new UxBlueprint { Objects = { new UxObject { Name = "Org Unit", Shape = UxDataShape.Tree }, new UxObject { Name = "Project" } } };
        var draft = new UxInventoryDraft
        {
            Objects =
            {
                new UxObject { Name = "Org Unit", Shape = "timeline" },
                new UxObject { Name = "Project", Shape = "gantt" },
                new UxObject { Name = "Service", Shape = "relations" }
            }
        };

        var (objects, _) = UxInventoryBuilder.Build(current, draft, null, null);

        Assert.Equal(UxDataShape.Tree, objects.Single(o => o.Name == "Org Unit").Shape);
        Assert.Equal(UxDataShape.Timeline, objects.Single(o => o.Name == "Project").Shape);
        Assert.Equal(UxDataShape.Network, objects.Single(o => o.Name == "Service").Shape);
    }

    [Fact]
    public void SameInventory_IsFalse_WhenAnObjectGainsAShape_EvenOneInferredFromAParentField()
    {
        var task = new UxTask { Id = "T-01", Object = "Org Unit", Kind = UxTaskKind.Create, Actors = { "HR" }, Placed = true };
        var current = new UxBlueprint { Objects = { new UxObject { Name = "Org Unit" } }, Tasks = { task } };
        var stated = new UxBlueprint { Objects = { new UxObject { Name = "Org Unit", Shape = UxDataShape.Tree } }, Tasks = { task } };
        var inferred = new UxBlueprint
        {
            Objects = { new UxObject { Name = "Org Unit", Fields = { new UxField { Name = "Parent Unit", Type = UxFieldType.Reference, Reference = "Org Unit" } } } },
            Tasks = { task }
        };

        Assert.False(UxDesignService.SameInventory(current, stated));
        Assert.False(UxDesignService.SameInventory(current, inferred));
        Assert.True(UxDesignService.SameInventory(stated, inferred)); // cùng hình dạng — nêu hay suy ra như nhau
    }

    // ---- Đối chiếu dashboard ↔ danh sách (PocAudit.CheckDashboardReconciliation) ----
    // Số dashboard là tổng hợp nên PocCrossScreenConsistency (so cùng MỘT bản ghi) mù với chúng; POC phải tự
    // chứng minh bằng một mục 'DASH-n' trong pocSelfTest().

    private static string DocWithScript(string screen, string script) =>
        PocTemplate.ReplaceScript(Doc(screen, "<div class=\"kpi\">3</div>"), script)!;

    [Fact]
    public void DashboardWithoutReconciliationSelfTest_IsAnIssue()
    {
        var outcome = PocAudit.RunDetailed(
            DocWithScript("Claim Dashboard", "function pocSelfTest(){ return [{ rule: 'BR-1', pass: true }]; }"),
            SpecWith("Claim Dashboard", UxPattern.Dashboard));

        Assert.Contains(outcome.Issues, i => i.Contains("'Claim Dashboard' have no reconciliation self-test", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("{ rule: 'DASH-1', pass: true }")]
    [InlineData("{ rule: \"DASH-2\", pass: true }")]
    [InlineData("{ rule: `DASH-1`, pass: true }")]
    public void DashboardWithReconciliationSelfTest_PassesTheGate(string entry)
    {
        var outcome = PocAudit.RunDetailed(
            DocWithScript("Claim Dashboard", "function pocSelfTest(){ return [" + entry + "]; }"),
            SpecWith("Claim Dashboard", UxPattern.Dashboard));

        Assert.DoesNotContain(outcome.Issues, i => i.Contains("reconciliation self-test", StringComparison.Ordinal));
    }

    // Không có màn dashboard thì không đòi gì — luật chỉ áp cho màn mang số tổng hợp.
    [Fact]
    public void NonDashboardScreen_NeedsNoReconciliationSelfTest()
    {
        var outcome = PocAudit.RunDetailed(
            DocWithScript("Claim List", "function pocSelfTest(){ return []; }"),
            SpecWith("Claim List", UxPattern.List));

        Assert.DoesNotContain(outcome.Issues, i => i.Contains("reconciliation self-test", StringComparison.Ordinal));
    }
}
