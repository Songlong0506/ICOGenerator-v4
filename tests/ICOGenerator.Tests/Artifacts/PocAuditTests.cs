using ICOGenerator.Services.Artifacts;
using Xunit;
using ICOGenerator.Services.Poc;

namespace ICOGenerator.Tests.Artifacts;

public class PocAuditTests
{
    // Minimal generated-file shape carrying the exact anchors PocAudit scans: the sidebar <nav>,
    // the pinned User/Imprint items OUTSIDE it (must never count as menu leaves), the content
    // region, the shell modals and the POC_SCRIPT region.
    private static string Doc(string nav, string content, string script = "var state = 1;", string[]? roles = null)
    {
        var doc =
            "<html><body>\n" +
            "<aside class=\"sidebar\">\n<nav class=\"sidebar-nav\">\n" + nav + "\n</nav>\n" +
            "<div class=\"sidebar-foot\">\n" +
            ViewAs(roles) +
            "  <div class=\"nav-item\" id=\"navUser\" data-bs-toggle=\"modal\" data-bs-target=\"#userModal\"><span class=\"nav-label\">EXTERNAL User Name</span></div>\n" +
            "  <div class=\"nav-item\" id=\"navImprint\" data-bs-toggle=\"modal\" data-bs-target=\"#imprintModal\"><span class=\"nav-label\">Imprint</span></div>\n" +
            "</div>\n</aside>\n" +
            PocTemplate.StartMarker + "\n" + content + "\n" + PocTemplate.EndMarker + "\n" +
            "<div class=\"modal fade\" id=\"userModal\"></div>\n" +
            "<div class=\"modal fade\" id=\"imprintModal\"></div>\n" +
            "    " + PocTemplate.ScriptStartMarker + "\n    <script>\n    " + PocTemplate.ScriptPlaceholder + "\n    </script>\n    " + PocTemplate.ScriptEndMarker + "\n" +
            "</body></html>";
        return script.Length == 0 ? doc : PocTemplate.ReplaceScript(doc, script)!;
    }

    private static string Leaf(string label) =>
        $"<div class=\"nav-item\" title=\"{label}\"><span class=\"nav-label\">{label}</span></div>";

    // Mục menu chỉ một số vai thấy được (khối VIEW AS lọc theo đúng thuộc tính này).
    private static string Leaf(string label, params string[] roles) =>
        $"<div class=\"nav-item\" title=\"{label}\" data-roles=\"{string.Join(",", roles)}\"><span class=\"nav-label\">{label}</span></div>";

    // Khối chuyển vai ghim cuối sidebar — thứ thay cho một màn đăng nhập giả trong bản demo.
    private static string ViewAs(string[]? roles) =>
        roles is null || roles.Length == 0
            ? string.Empty
            : "  <div class=\"view-as\" id=\"viewAs\"><div class=\"view-as-list\" id=\"viewAsList\">"
              + string.Concat(roles.Select((r, i) =>
                    $"<button type=\"button\" class=\"view-as-item{(i == 0 ? " active" : "")}\" data-role=\"{r}\">{r}</button>"))
              + "</div></div>\n";

    private static string Group(string label, params string[] children) =>
        "<div class=\"nav-group open\">" +
        $"<div class=\"nav-item\" title=\"{label}\"><span class=\"nav-label\">{label}</span>" +
        "<svg class=\"ico nav-chevron\" viewBox=\"0 0 24 24\"><path d=\"M6 9l6 6 6-6\" /></svg></div>" +
        "<div class=\"nav-sub\">" + string.Concat(children.Select(Leaf)) + "</div></div>";

    private static string Section(string view, string inner = "x") =>
        $"<section class=\"page-view\" data-view=\"{view}\">{inner}</section>";

    [Fact]
    public void Ok_WhenEveryLeafHasASection_CaseInsensitive()
    {
        var doc = Doc(Leaf("Dashboard") + Leaf("Orders"), Section("dashboard") + Section("Orders"));

        var report = PocAudit.Run(doc, PocSpec.Empty);

        Assert.StartsWith("POC audit: OK", report);
        Assert.Contains("2 menu leaves, 2 screens", report);
    }

    // GOM NHÓM MENU — nhóm menu là quyết định của bản thiết kế UX, chở trong § 5 của spec (khuôn do
    // UxBlueprintRenderer.RenderNavigationTree viết). Bản demo phải giữ đúng nhóm: để phẳng thì luồng nghiệp vụ
    // chính bị đẩy xuống cuối sidebar.
    private static PocSpec GroupedSpec(params (string Label, string[] Screens)[] groups)
    {
        var nav = string.Concat(groups.Select(g =>
            $"  - {g.Label}\n" + string.Concat(g.Screens.Select(sc => $"    - {sc}\n"))));
        var screens = groups.SelectMany(g => g.Screens).Prepend("JD Library").ToList();
        return PocSpec.Parse(
            "## 5. Navigation Structure\n- Vai «HRBP» — mở đầu ở: JD Library\n  - JD Library\n" + nav
            + "## 6c. UX Blueprint\n"
            + string.Concat(screens.Select(sc => $"### {sc}\n- Pattern: list · Object: - · Audience: HRBP · Entry: nav\n")));
    }

    private static readonly string[] ThreeCatalogs = ["JobTitle Catalog", "Skill Catalog", "Degree Catalog"];
    private static readonly string[] ThreeReports = ["Headcount Report", "Turnover Report", "Payroll Report"];

    [Fact]
    public void ReportsDesignedGroupLeftFlatInTheRootMenu()
    {
        var nav = Leaf("JD Library") + string.Concat(ThreeCatalogs.Select(Leaf));
        var content = Section("JD Library") + string.Concat(ThreeCatalogs.Select(c => Section(c)));

        var report = PocAudit.Run(Doc(nav, content), GroupedSpec(("Catalogs", ThreeCatalogs)));

        Assert.Contains("ISSUES", report);
        Assert.Contains("nhóm 'Catalogs'", report);
        Assert.Contains("'JobTitle Catalog'", report);
        Assert.DoesNotContain("'JD Library'", report);
    }

    [Fact]
    public void NoGroupingIssue_WhenTheDesignedGroupIsKept()
    {
        var nav = Leaf("JD Library") + Group("Catalogs", ThreeCatalogs);
        var content = Section("JD Library") + string.Concat(ThreeCatalogs.Select(c => Section(c)));

        var report = PocAudit.Run(Doc(nav, content), GroupedSpec(("Catalogs", ThreeCatalogs)));

        Assert.DoesNotContain("§5 Navigation Structure", report);
    }

    // Tên màn hình không còn quyết định gì: spec không gom thì ba màn "… Catalog" để phẳng cũng không bị bắt.
    [Fact]
    public void NoGroupingIssue_WhenTheDesignDidNotGroup()
    {
        var nav = Leaf("JD Library") + string.Concat(ThreeCatalogs.Select(Leaf));
        var content = Section("JD Library") + string.Concat(ThreeCatalogs.Select(c => Section(c)));

        Assert.StartsWith("POC audit: OK", PocAudit.Run(Doc(nav, content), PocSpec.Empty));
    }

    [Fact]
    public void ReportsDesignedGroupSplitAcrossTwoGroups()
    {
        var nav = Group("Nhân sự", "Headcount Report", "Turnover Report") + Group("Chi phí", "Payroll Report");
        var content = string.Concat(ThreeReports.Select(r => Section(r)));

        var report = PocAudit.Run(Doc(nav, content), GroupedSpec(("Reports", ThreeReports)));

        Assert.Contains("ISSUES", report);
        Assert.Contains("nhóm 'Reports'", report);
        Assert.Contains("2 nhóm khác nhau", report);
    }

    [Fact]
    public void ReportsEachDesignedGroupSeparately()
    {
        var nav = string.Concat(ThreeCatalogs.Concat(ThreeReports).Select(Leaf));
        var content = string.Concat(ThreeCatalogs.Concat(ThreeReports).Select(x => Section(x)));

        var report = PocAudit.Run(Doc(nav, content), GroupedSpec(("Catalogs", ThreeCatalogs), ("Reports", ThreeReports)));

        Assert.Contains("nhóm 'Catalogs'", report);
        Assert.Contains("nhóm 'Reports'", report);
    }

    [Fact]
    public void ReportsMenuLeafWithoutSection()
    {
        var doc = Doc(Leaf("Dashboard") + Leaf("Reports"), Section("Dashboard"));

        var report = PocAudit.Run(doc, PocSpec.Empty);

        Assert.Contains("ISSUES", report);
        Assert.Contains("'Reports'", report);
    }

    [Fact]
    public void GroupHeaderIsNotALeaf_ButItsChildrenAre()
    {
        // "Manage" only expands; its children open screens. Only the missing CHILD is an issue.
        var doc = Doc(Group("Manage", "Users", "Teams"), Section("Users"));

        var report = PocAudit.Run(doc, PocSpec.Empty);

        Assert.DoesNotContain("'Manage'", report);
        Assert.Contains("'Teams'", report);
    }

    [Fact]
    public void WarnsOnSectionUnreachableFromMenu()
    {
        var doc = Doc(Leaf("Home"), Section("Home") + Section("Login"));

        var report = PocAudit.Run(doc, PocSpec.Empty);

        Assert.Contains("WARNINGS", report);
        Assert.Contains("data-view=\"Login\"", report);
        Assert.Contains("pocNavigate('Login')", report);
    }

    [Fact]
    public void ReportsReservedShellIdReuse_AndPlainDuplicates()
    {
        var content = Section("Home",
            "<div class=\"modal fade\" id=\"userModal\">reuses shell id</div>" +
            "<span id=\"twice\"></span><span id=\"twice\"></span>");

        var report = PocAudit.Run(Doc(Leaf("Home"), content), PocSpec.Empty);

        Assert.Contains("reserved by the shell", report);
        Assert.Contains("Duplicate id 'twice'", report);
    }

    [Fact]
    public void ReportsModalTriggerPointingAtMissingId()
    {
        var content = Section("Home", "<button class=\"btn\" data-bs-toggle=\"modal\" data-bs-target=\"#ghostModal\">Open</button>");

        var report = PocAudit.Run(Doc(Leaf("Home"), content), PocSpec.Empty);

        Assert.Contains("'#ghostModal'", report);
    }

    [Fact]
    public void ReportsCrudTableWithoutForm()
    {
        var content = Section("Home",
            "<table data-crud-table=\"order\"><thead><tr><th data-field=\"customer\">Customer</th><th data-actions></th></tr></thead><tbody></tbody></table>");

        var report = PocAudit.Run(Doc(Leaf("Home"), content), PocSpec.Empty);

        Assert.Contains("data-crud-table=\"order\"", report);
        Assert.Contains("data-crud-form", report);
    }

    [Fact]
    public void ReportsCrudFieldMismatch()
    {
        var content = Section("Home",
            "<table data-crud-table=\"order\"><thead><tr><th data-field=\"customer\">Customer</th><th data-field=\"status\">Status</th><th data-actions></th></tr></thead><tbody></tbody></table>" +
            "<div class=\"modal fade\" id=\"orderModal\"><form data-crud-form=\"order\"><input name=\"customer\"><button type=\"submit\">Save</button></form></div>");

        var report = PocAudit.Run(Doc(Leaf("Home"), content), PocSpec.Empty);

        Assert.Contains("[status]", report);
        Assert.DoesNotContain("[customer", report);
    }

    [Fact]
    public void WellWiredCrud_ReportsNothing()
    {
        var content = Section("Home",
            "<table data-crud-table=\"order\" data-crud-modal=\"#orderModal\"><thead><tr><th data-field=\"customer\">Customer</th><th data-actions></th></tr></thead><tbody></tbody></table>" +
            "<div class=\"modal fade\" id=\"orderModal\"><form data-crud-form=\"order\"><input name=\"customer\"><button type=\"submit\">Save</button></form></div>");

        var report = PocAudit.Run(Doc(Leaf("Home"), content), PocSpec.Empty);

        Assert.StartsWith("POC audit: OK", report);
        Assert.Contains("CRUD entities: order", report);
    }

    [Fact]
    public void InstructionalHtmlComments_DoNotProduceFalsePositives()
    {
        // The shell template ships a big instructional comment full of example markup; none of it is
        // real content, so it must not surface as entities, triggers or screens.
        var content =
            "<!-- example: <table data-crud-table=\"ENTITY\" data-crud-modal=\"#formModalId\"> and\n" +
            "     <section class=\"page-view\" data-view=\"LABEL\"> with data-bs-target=\"#someId\" -->\n" +
            Section("Home");

        var report = PocAudit.Run(Doc(Leaf("Home"), content), PocSpec.Empty);

        Assert.StartsWith("POC audit: OK", report);
        Assert.DoesNotContain("ENTITY", report);
        Assert.DoesNotContain("LABEL", report);
    }

    [Fact]
    public void StyleBlockMentioningScriptTag_DoesNotSwallowTheDocument()
    {
        // The shell's CSS carries a comment with the literal text "<script>"; a naive script-strip
        // starting there would swallow nav and sections and report an empty POC.
        var doc = Doc(Leaf("Home"), Section("Home"));
        doc = doc.Replace("<html><body>",
            "<html><head><style>/* the <script> toggles .active on nav clicks */</style></head><body>");

        var report = PocAudit.Run(doc, PocSpec.Empty);

        Assert.StartsWith("POC audit: OK", report);
        Assert.Contains("1 menu leaves, 1 screens", report);
    }

    [Fact]
    public void WarnsOnDuplicateFormsForOneEntity_WithoutFakeFieldMismatch()
    {
        // The classic slip: an empty wrapper <form> around the table plus the real form in the modal.
        // Field coverage is judged across both (no fake mismatch), the duplication itself is warned.
        var content = Section("Home",
            "<form data-crud-form=\"order\"><table data-crud-table=\"order\" data-crud-modal=\"#orderModal\"><thead><tr><th data-field=\"customer\">Customer</th><th data-actions></th></tr></thead><tbody></tbody></table></form>" +
            "<div class=\"modal fade\" id=\"orderModal\"><form data-crud-form=\"order\"><input name=\"customer\"><button type=\"submit\">Save</button></form></div>");

        var report = PocAudit.Run(Doc(Leaf("Home"), content), PocSpec.Empty);

        Assert.Contains("2 <form data-crud-form=\"order\">", report);
        Assert.DoesNotContain("ISSUES", report);
    }

    [Fact]
    public void WarnsWhenPocScriptStillEmpty()
    {
        var doc = Doc(Leaf("Home"), Section("Home"), script: "");

        var report = PocAudit.Run(doc, PocSpec.Empty);

        Assert.Contains("WARNINGS", report);
        Assert.Contains("SetPocScript", report);
        Assert.Contains("POC script: empty.", report);
    }

    [Fact]
    public void ReportsSeedPlaceholder_WhenSetPocContentNeverRan()
    {
        var doc = Doc(Leaf("Home"), PocTemplate.Placeholder);

        var report = PocAudit.Run(doc, PocSpec.Empty);

        Assert.Contains("SetPocContent", report);
    }

    [Fact]
    public void WarnsOnInlineScriptInsideContent()
    {
        var doc = Doc(Leaf("Home"), Section("Home", "<script>var sneaky = 1;</script>"));

        var report = PocAudit.Run(doc, PocSpec.Empty);

        Assert.Contains("inline <script>", report);
    }

    // ---- Feature-parity gate: the audit compares the demo against the parsed AI Design Spec ----

    private static PocSpec Spec(string[] screens, params string[] rules) =>
        PocSpec.Parse("## 6. Screens To Generate\n"
            + string.Concat(screens.Select(s => $"### {s}\n"))
            + "## 8. Business Rules\n"
            + string.Concat(rules.Select(r => $"- {r}\n")));

    [Fact]
    public void ReportsSpecScreenMissingFromDemo_AndCoverageCount()
    {
        var doc = Doc(Leaf("Đăng nhập"), Section("Đăng nhập"));

        var report = PocAudit.Run(doc, Spec(["Đăng nhập", "Chấm điểm cuối năm"]));

        Assert.Contains("ISSUES", report);
        Assert.Contains("'Chấm điểm cuối năm'", report);
        Assert.Contains("spec coverage: 1/2 spec screens", report);
    }

    [Fact]
    public void SpecScreenMatchesSectionByContainment()
    {
        // Spec heading "Màn hình Đăng nhập" vs a section simply labelled "Đăng nhập" — same screen.
        var doc = Doc(Leaf("Đăng nhập"), Section("Đăng nhập"));

        var report = PocAudit.Run(doc, Spec(["Màn hình Đăng nhập"]));

        Assert.StartsWith("POC audit: OK", report);
        Assert.Contains("spec coverage: 1/1 spec screens", report);
    }

    [Fact]
    public void EmptyScriptBecomesAnIssue_WhenSpecDeclaresBusinessRules()
    {
        var doc = Doc(Leaf("Home"), Section("Home"), script: "");

        var report = PocAudit.Run(doc, Spec(["Home"], "BR-1: Tổng trọng số = 100%"));

        Assert.Contains("ISSUES", report);
        Assert.Contains("1 business rule(s)", report);
    }

    [Fact]
    public void EchoesBusinessRulesAsSelfCheckChecklist()
    {
        var doc = Doc(Leaf("Home"), Section("Home"));

        var report = PocAudit.Run(doc, Spec(["Home"], "BR-1: Tổng trọng số = 100%", "BR-2: Ký xong thì khoá chỉnh sửa"));

        Assert.Contains("BUSINESS RULES from the AI Design Spec", report);
        Assert.Contains("1. BR-1: Tổng trọng số = 100%", report);
        Assert.Contains("2. BR-2: Ký xong thì khoá chỉnh sửa", report);
    }

    [Fact]
    public void EmptySpec_KeepsTheWiringOnlyBehaviour()
    {
        var doc = Doc(Leaf("Home"), Section("Home"));

        var report = PocAudit.Run(doc, PocSpec.Empty);

        Assert.StartsWith("POC audit: OK", report);
        Assert.DoesNotContain("spec coverage", report);
        Assert.DoesNotContain("BUSINESS RULES", report);
    }

    // ---- RunDetailed: phần cấu trúc cho bản chụp "Máy đã tự kiểm" (PocVerification) ----

    [Fact]
    public void RunDetailed_ReturnsStructuredIssuesAndCoverage_MatchingTheRenderedReport()
    {
        var spec = PocSpec.Parse("## 6. Screens To Generate\n### Home\n### Reports\n");
        var doc = Doc(Leaf("Home"), Section("Home"));

        var outcome = PocAudit.RunDetailed(doc, spec);

        Assert.Equal(2, outcome.SpecScreens);
        Assert.Equal(1, outcome.CoveredScreens);
        Assert.Contains(outcome.Issues, i => i.Contains("'Reports'"));
        // Report render và danh sách cấu trúc phải kể cùng một chuyện.
        foreach (var issue in outcome.Issues)
            Assert.Contains(issue, outcome.Report);
        Assert.Equal(outcome.Report, PocAudit.Run(doc, spec));
    }

    // --- VAI / khối VIEW AS ---

    private static PocSpec SpecWithRoles(string[] screens, params string[] roles) =>
        PocSpec.Parse("## 6. Screens To Generate\n"
            + string.Concat(screens.Select(s => $"### {s}\n"))
            + "## 6b. Permission Matrix\n"
            + string.Concat(roles.Select((r, i) => $"- PM-{i + 1} ({screens[0]}): xem — {r} (của mình)\n")));

    [Fact]
    public void ReportsMissingViewAsSwitcher_WhenSpecHasSeveralRoles()
    {
        var doc = Doc(Leaf("Đơn của tôi") + Leaf("Duyệt đơn"), Section("Đơn của tôi") + Section("Duyệt đơn"));

        var report = PocAudit.Run(doc, SpecWithRoles(["Đơn của tôi", "Duyệt đơn"], "Nhân viên", "Quản lý"));

        Assert.Contains("ISSUES", report);
        Assert.Contains("Permission Matrix names 2 roles", report);
        Assert.Contains("VIEW AS", report);
        Assert.Contains("no VIEW AS roles", report);
    }

    [Fact]
    public void ReportsDataRolesNamingAnUndeclaredRole()
    {
        var doc = Doc(
            Leaf("Đơn của tôi") + Leaf("Duyệt đơn", "Quan ly"),
            Section("Đơn của tôi") + Section("Duyệt đơn"),
            roles: ["Nhân viên", "Quản lý"]);

        var report = PocAudit.Run(doc, SpecWithRoles(["Đơn của tôi", "Duyệt đơn"], "Nhân viên", "Quản lý"));

        Assert.Contains("ISSUES", report);
        Assert.Contains("'Quan ly' is not a VIEW AS role", report);
    }

    [Fact]
    public void ReportsRoleThatCanOpenNothing()
    {
        var doc = Doc(
            Leaf("Đơn chờ duyệt", "Quản lý") + Leaf("Duyệt đơn", "Quản lý"),
            Section("Đơn chờ duyệt") + Section("Duyệt đơn"),
            roles: ["Quản lý", "HR"]);

        var report = PocAudit.Run(doc, SpecWithRoles(["Đơn chờ duyệt", "Duyệt đơn"], "Quản lý", "HR"));

        Assert.Contains("ISSUES", report);
        Assert.Contains("visible to the VIEW AS role 'HR'", report);
    }

    // VAI NỀN: ai cũng là nhân viên, nên mục gắn Employee/Nhân viên là mục MỌI vai đều mở được — đúng như
    // roleAllows của shell. Bản demo Working Time Monitoring gắn "Time Record List" cho riêng Employee và
    // vai HR/Security Guard mất luôn màn khai giờ của chính họ; audit không được báo "sidebar trống" cho
    // một vai mà shell vẫn cho mở màn nhân viên.
    [Theory]
    [InlineData("Nhân viên")]
    [InlineData("Employee")]
    public void BaseRoleTag_OpensTheItemToEveryRole(string baseRole)
    {
        var doc = Doc(
            Leaf("Đơn của tôi", baseRole) + Leaf("Duyệt đơn", baseRole),
            Section("Đơn của tôi") + Section("Duyệt đơn"),
            roles: [baseRole, "Quản lý"]);

        var report = PocAudit.Run(doc, SpecWithRoles(["Đơn của tôi", "Duyệt đơn"], baseRole, "Quản lý"));

        Assert.DoesNotContain("visible to the VIEW AS role", report);
    }

    [Fact]
    public void WarnsAboutLoginScreenTheSpecNeverAskedFor()
    {
        var doc = Doc(Leaf("Đơn của tôi"), Section("Đăng nhập") + Section("Đơn của tôi"));

        var report = PocAudit.Run(doc, Spec(["Đơn của tôi"]));

        Assert.Contains("WARNINGS", report);
        Assert.Contains("login gate the spec never asked for", report);
    }

    [Fact]
    public void Ok_WhenRolesAreDeclaredAndEveryTagMatches()
    {
        var doc = Doc(
            Leaf("Đơn của tôi") + Leaf("Duyệt đơn", "Quản lý"),
            Section("Đơn của tôi") + Section("Duyệt đơn"),
            roles: ["Nhân viên", "Quản lý"]);

        var report = PocAudit.Run(doc, SpecWithRoles(["Đơn của tôi", "Duyệt đơn"], "Nhân viên", "Quản lý"));

        Assert.StartsWith("POC audit: OK", report);
        Assert.Contains("VIEW AS roles: Nhân viên / Quản lý (first = default)", report);
    }

    // Tên NGƯỜI được dựng thành mục VIEW AS (bản demo Locker Management: "Luong The Tho", "Nguyen Minh
    // Tri"… lấy từ danh sách persona ở mục 9 của spec) — lộ tên nhân viên thật trên bản demo và quyền gắn
    // vào người. Là ISSUE, không chỉ cảnh báo.
    [Fact]
    public void ReportsPersonNameInViewAs_AsIssue()
    {
        var doc = Doc(
            Leaf("Đơn của tôi") + Leaf("Duyệt đơn", "Nguyen Minh Tri"),
            Section("Đơn của tôi") + Section("Duyệt đơn"),
            roles: ["Bui Huy Cuong", "Nguyen Minh Tri"]);

        var report = PocAudit.Run(doc, SpecWithRoles(["Đơn của tôi", "Duyệt đơn"], "Nhân viên", "Quản lý"));

        Assert.Contains("ISSUES", report);
        Assert.Contains("VIEW AS entry 'Nguyen Minh Tri' is not a role of the AI Design Spec", report);
        Assert.Contains("VIEW AS entry 'Bui Huy Cuong' is not a role of the AI Design Spec", report);
    }

    // Vai chỉ có ở "§ 2. Target Users / Actors" (không có dòng nào ở 6b) vẫn là vai hợp lệ, và tên vai
    // của spec kèm chú thích trong ngoặc vẫn khớp nhãn ngắn — không báo oan.
    [Fact]
    public void AcceptsRoleNamedOnlyInActorsSection()
    {
        var spec = PocSpec.Parse("""
            ## 2. Target Users / Actors
            - Nhân viên (người cần tủ): tạo ticket.
            - Quản trị viên của ứng dụng: gán quyền FCM.
            ## 6. Screens To Generate
            ### 6.1. Đơn của tôi
            ### 6.2. Gán quyền
            ## 6b. Permission Matrix
            - PM-1 (Đơn của tôi): xem — Nhân viên (người cần tủ) (của mình)
            """);
        var doc = Doc(
            Leaf("Đơn của tôi", "Nhân viên") + Leaf("Gán quyền", "Quản trị viên của ứng dụng"),
            Section("Đơn của tôi") + Section("Gán quyền"),
            roles: ["Nhân viên", "Quản trị viên của ứng dụng"]);

        var report = PocAudit.Run(doc, spec);

        Assert.StartsWith("POC audit: OK", report);
    }

    // ── Các ca mà phép quét bằng regex làm sai ───────────────────────────────────────────────────────
    // Nội dung feature bên trong khung vỏ do MODEL viết, nên nó không giữ đúng hình dạng mà mẫu regex
    // giả định. Mỗi ca dưới đây bản cũ đều báo "OK" hoặc báo lỗi ma — xem PocDom.

    // Thuộc tính đứng TRƯỚC class. Mẫu cũ là chuỗi cố định `<div class="nav-item`, nên mục này biến mất
    // khỏi danh sách lá: audit không thấy nó thiếu section, và báo OK.
    [Fact]
    public void NavItem_WithAttributesBeforeClass_IsStillFound()
    {
        var nav = "<div data-roles=\"Quản lý\" class=\"nav-item\" title=\"Đơn hàng\"><span class=\"nav-label\">Đơn hàng</span></div>";

        var report = PocAudit.Run(Doc(nav, Section("Đơn hàng")), PocSpec.Empty);

        // Summary đếm số lá menu: mục này phải được TÍNH, không chỉ "không gây lỗi". Bản cũ đếm 0 lá
        // (mẫu chuỗi cố định `<div class="nav-item` không khớp) và vẫn báo OK — im lặng mà sai.
        Assert.Contains("Summary: 1 menu leaves", report);
        Assert.StartsWith("POC audit: OK", report);
    }

    // Mục menu KHÔNG có section: phải bị bắt kể cả khi thuộc tính đứng trước class.
    [Fact]
    public void NavItem_WithAttributesBeforeClass_StillReportsMissingSection()
    {
        var nav = "<div data-roles=\"Quản lý\" class=\"nav-item\"><span class=\"nav-label\">Đơn hàng</span></div>";

        var report = PocAudit.Run(Doc(nav, Section("Dashboard")), PocSpec.Empty);

        Assert.DoesNotContain("POC audit: OK", report);
        Assert.Contains("Đơn hàng", report);
    }

    // id nhắc trong JavaScript KHÔNG phải phần tử. Bản cũ quét id trên html THÔ (không phải bản đã bỏ
    // script), nên một chuỗi 'id="ordersTable"' trong code bị tính là id thứ hai và báo trùng id ma.
    [Fact]
    public void IdMentionedInScript_IsNotCountedAsDuplicate()
    {
        var script = "var tpl = '<tr id=\"ordersTable\"></tr>'; var x = 1;";
        var doc = Doc(Leaf("Orders"), Section("Orders", "<table id=\"ordersTable\"></table>"), script);

        var report = PocAudit.Run(doc, PocSpec.Empty);

        Assert.DoesNotContain("Duplicate id", report);
    }

    // data-id KHÔNG phải id. Mẫu cũ `\bid="…"` khớp cả nó vì '-' là một ranh giới từ, nên hai hàng cùng
    // data-id="row1" bị báo trùng id.
    [Fact]
    public void DataIdAttribute_IsNotMistakenForAnId()
    {
        var content = Section("Orders",
            "<table><tr data-id=\"row1\"><td>a</td></tr><tr data-id=\"row1\"><td>b</td></tr></table>");

        var report = PocAudit.Run(Doc(Leaf("Orders"), content), PocSpec.Empty);

        Assert.DoesNotContain("Duplicate id", report);
    }

    // Dấu '>' trong giá trị thuộc tính. Mẫu `<section\b[^>]*>` cắt thẻ ngay tại đó nên phần data-view
    // nằm sau bị mất, section coi như không tồn tại và mục menu bị báo thiếu section.
    [Fact]
    public void GreaterThanInsideAttributeValue_DoesNotTruncateTheTag()
    {
        var content = "<section class=\"page-view\" title=\"doanh thu > 0\" data-view=\"Báo cáo\">x</section>";

        var report = PocAudit.Run(Doc(Leaf("Báo cáo"), content), PocSpec.Empty);

        Assert.StartsWith("POC audit: OK", report);
    }

    // Bảng LỒNG trong bảng. Bản cũ cắt chuỗi từ thẻ mở tới "</table>" gần nhất, nên thẻ đóng của bảng
    // TRONG kết thúc phạm vi của bảng NGOÀI: các cột data-field phía sau bị bỏ sót và lỗi thiếu control
    // tương ứng không bao giờ được báo.
    [Fact]
    public void NestedTable_DoesNotCutTheOuterTableScopeShort()
    {
        var content = Section("Orders",
            "<table data-crud-table=\"Order\">"
            + "<tr><td><table><tr><td>lồng</td></tr></table></td></tr>"
            + "<tr><td data-field=\"total\">1</td></tr>"
            + "</table>"
            + "<form data-crud-form=\"Order\"><input name=\"code\" /></form>");

        var report = PocAudit.Run(Doc(Leaf("Orders"), content), PocSpec.Empty);

        // 'total' nằm SAU bảng lồng: phải vẫn được soát và báo là không có control nào tên như vậy.
        Assert.Contains("total", report);
    }
}
