using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Poc;
using Xunit;

namespace ICOGenerator.Tests.Artifacts;

public class PocSpecTests
{
    // The shape the BA prompt pins: one ### heading per screen in section 6, one bullet per rule in
    // section 10; other sections carry bullets/headings that must NOT leak into the checklist.
    private const string Spec = """
        # AI Design Spec
        ## 1. Project Goal
        - Quản lý mục tiêu cá nhân
        ## 5. Navigation Structure
        - Đăng nhập
        - Mục tiêu
        ## 6. Screens To Generate
        ### 6.1. Màn hình: Đăng nhập (/login)
        - Form: username, password
        ### 6.2 Danh sách mục tiêu
        - Bảng: tên, trọng số, trạng thái
        ### **Chấm điểm cuối năm**
        - Chỉ Manager thấy
        ## 7. UI/UX Direction
        ### Không phải màn hình
        - Sidebar trái
        ## 8. Business Rules
        - BR-1: Tổng trọng số của 5 mục tiêu phải bằng 100%
        - BR-2: Điểm trung bình = Σ(điểm × trọng số)
          - chi tiết lồng nhau không phải rule riêng
        1. BR-3: Sau khi ký thì khoá chỉnh sửa
        - N/A
        ## 9. Developer Instructions
        - Generate POC chạy được
        """;

    [Fact]
    public void ParsesScreenHeadings_CleaningNumberingLabelRouteAndEmphasis()
    {
        var spec = PocSpec.Parse(Spec);

        Assert.Equal(["Đăng nhập", "Danh sách mục tiêu", "Chấm điểm cuối năm"], spec.Screens);
    }

    [Fact]
    public void ParsesTopLevelRuleBullets_SkippingNestedDetailsAndPlaceholders()
    {
        var spec = PocSpec.Parse(Spec);

        Assert.Equal(3, spec.Rules.Count);
        Assert.Contains("BR-1: Tổng trọng số của 5 mục tiêu phải bằng 100%", spec.Rules);
        Assert.Contains("BR-3: Sau khi ký thì khoá chỉnh sửa", spec.Rules);
        Assert.DoesNotContain(spec.Rules, r => r.Contains("lồng nhau"));
        Assert.DoesNotContain(spec.Rules, r => r.Contains("N/A", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void HeadingsOutsideTheScreensSection_AreNotScreens()
    {
        var spec = PocSpec.Parse(Spec);

        Assert.DoesNotContain(spec.Screens, s => s.Contains("Không phải màn hình"));
    }

    [Fact]
    public void SpecWithoutThePinnedShape_YieldsEmptyChecklist()
    {
        var spec = PocSpec.Parse("# AI Design Spec\n## 6. Screens To Generate\n- Đăng nhập: form login\n- Danh sách: bảng");

        Assert.Empty(spec.Screens); // bullets, not ### headings — old spec, coverage silently skipped
        Assert.Empty(spec.Rules);
        Assert.Same(PocSpec.Empty, spec);
    }

    [Fact]
    public void EmptyOrNullSpec_YieldsEmptyChecklist()
    {
        Assert.Same(PocSpec.Empty, PocSpec.Parse(null));
        Assert.Same(PocSpec.Empty, PocSpec.Parse("   "));
    }

    [Theory]
    [InlineData("Màn hình Đăng nhập", "Đăng nhập", true)]   // containment either way
    [InlineData("Đăng nhập", "Màn hình Đăng nhập", true)]
    [InlineData("Danh sách mục tiêu", "danh sách  mục tiêu", true)] // case/whitespace-insensitive
    [InlineData("Chấm điểm", "Đăng nhập", false)]
    [InlineData("Vô", "Vô cùng dài", false)] // too short for containment — exact only
    public void Matches_PairsSpecScreenWithPocLabel(string specScreen, string label, bool expected)
    {
        Assert.Equal(expected, PocSpec.Matches(specScreen, label));
    }

    // --- § 6b. Permission Matrix → danh sách vai của khối VIEW AS ---

    [Fact]
    public void Parse_ReadsRolesFromPermissionMatrix()
    {
        var spec = PocSpec.Parse("""
            ## 6. Screens To Generate
            ### 6.1. JD Library

            ## 6b. Permission Matrix (vai trò nào làm được gì trên màn hình nào)
            - PM-1 (JD Library): xem danh sách JD — Nhân viên (của mình)
            - PM-2 (JD Library): duyệt JD — HRBP, HoD (của đơn vị)
            - PM-3 (HRBP Assignment): phân công HRBP — Admin (tất cả)
            """);

        Assert.Equal(new[] { "Nhân viên", "HRBP", "HoD", "Admin" }, spec.Roles);
        // Mục 6b KHÔNG được đọc nhầm thành màn hình dù tiêu đề của nó có chữ "màn hình".
        Assert.Equal(new[] { "JD Library" }, spec.Screens);
    }

    [Fact]
    public void Parse_StripsScopeFromEveryRole_NotOnlyTheLast()
    {
        // Mỗi vai mang phạm vi riêng: gỡ ngoặc một lần trên cả chuỗi từng sinh ra vai
        // "Maintenance Shift Leader (của đơn vị)", chiếm suất MaxRoles và đẩy vai thật ra ngoài. Ngoặc MÔ TẢ
        // đứng trước ngoặc phạm vi vẫn thuộc tên vai, và dấu phẩy trong ngoặc không tách vai.
        var spec = PocSpec.Parse("""
            ## 6b. Permission Matrix
            - PM-1 (Dashboard): xem báo cáo — Maintenance Shift Leader (của đơn vị), Line Leader (của đơn vị), TEF Head (tất cả)
            - PM-2 (Work Order List): tra cứu — Operator (của mình), Maintenance Shift Leader (tất cả), Maintenance Technician (của mình)
            - PM-3 (Master Data): lịch ca — PC (Production Control, Admin) (tất cả)
            """);

        Assert.Equal(
            new[] { "Maintenance Shift Leader", "Line Leader", "TEF Head", "Operator", "Maintenance Technician", "PC (Production Control, Admin)" },
            spec.Roles);
        // VIEW AS ghi tên ngắn: vai viết tắt 2 chữ vẫn phải được nhận là vai của spec.
        Assert.True(spec.IsKnownRole("PC"));
        Assert.False(spec.IsKnownRole("Nguyen Van A"));
    }

    [Fact]
    public void Parse_IgnoresPermissionPlaceholderAndMalformedLines()
    {
        var spec = PocSpec.Parse("""
            ## 6b. Permission Matrix
            - Không có
            - PM-1: dòng thiếu phần vai trò
            """);

        Assert.Empty(spec.Roles);
    }

    // --- § 2. Target Users / Actors → tập vai ĐƯỢC PHÉP (không bắt buộc) ---

    [Fact]
    public void Parse_ReadsActorNames_AndIsKnownRoleCoversBothSections()
    {
        var spec = PocSpec.Parse("""
            ## 2. Target Users / Actors
            - **FCM** (người quản lý tủ): quản lý danh sách tủ.
            - Quản trị viên của ứng dụng: gán / gỡ quyền FCM.
            - Owner (một người dùng duy nhất, không đăng nhập).
            - Danh sách nhân sự lấy từ COMPAS, ứng dụng chỉ để chọn và hiển thị, không có màn quản lý nhân sự.
            ## 6b. Permission Matrix
            - PM-1 (Locker List): xem — FCM (tất cả)
            - PM-2 (Locker Request List): tạo ticket — Nhân viên (người cần tủ) (của mình)
            """);

        Assert.Equal(new[] { "FCM", "Quản trị viên của ứng dụng", "Owner" }, spec.Actors);
        Assert.Equal(new[] { "FCM", "Nhân viên (người cần tủ)" }, spec.Roles);
        Assert.True(spec.IsKnownRole("Nhân viên"));
        Assert.True(spec.IsKnownRole("Quản trị viên của ứng dụng"));
        Assert.False(spec.IsKnownRole("Luong The Tho"));
    }

    [Fact]
    public void IsKnownRole_AcceptsAnything_WhenSpecNamesNoRole()
    {
        Assert.True(PocSpec.Empty.IsKnownRole("Luong The Tho"));
    }
}
