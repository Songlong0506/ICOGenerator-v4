using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Domain;
using ICOGenerator.Services.Requirements;
using Xunit;
using ICOGenerator.Services.Requirements.Documents;
using ICOGenerator.Services.Requirements.Ux;

namespace ICOGenerator.Tests.Requirements;

// Hình dạng prompt sinh AI Design Spec sau đợt dọn theo log BAAiDesignSpec của dự án PTW (2026-12-06, 74.622 ký
// tự user + 11.364 ký tự system): luật sống MỘT chỗ ở system prompt, prompt người dùng chỉ chở dữ liệu. Các test
// chốt: (1) không khối dữ liệu nào còn mang đoạn "Bắt buộc với…" nhắc lại system prompt; (2) những luật trước đây
// chỉ nằm trong các đoạn đó (thông báo, Ô ĐẾM của báo cáo, bước ngoại lệ của luồng) đã có mặt ở system prompt —
// gỡ ở một nơi mà quên thêm ở nơi kia là luật biến mất không ai thấy; (3) khối bản thiết kế không còn gửi điều
// hướng theo vai (§5 do code chèn) và §5 chỉ còn một dòng giữ chỗ.
public class AiDesignSpecPromptTests
{
    private const string SpecPromptKey = "BusinessAnalyst/ai-design-spec.v1.md";

    [Fact]
    public void UserPrompt_CarriesData_WithoutRepeatingSystemRules()
    {
        var prompt = new RequirementPromptBuilder().BuildAiDesignSpec(
            new Project { Name = "PTW", Description = "Giấy phép làm việc" },
            "# Brief",
            currentAiDesignSpec: string.Empty,
            organizationContext: "## Nền tảng đã chốt",
            realSampleData: "Ngày | Công ty",
            permissionMatrix: "* Permit List\n  - Tạo đề nghị: Bosch PIC (của mình)",
            flowMap: "* Xin giấy phép · vai: Bosch PIC",
            uxBlueprint: "### Màn hình\n* Permit List — dạng: danh sách",
            reportMap: "- On-Site Headcount Report",
            patternGuide: "- Màn dạng **nhập liệu nhiều bước** (`wizard`): …",
            permissionConflicts: "- Vai «Bosch Electrician» có màn trong bản thiết kế (Permit Detail) nhưng bảng phân quyền không cho vai này quyền nào.");

        Assert.DoesNotContain("Bắt buộc với", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("Your task", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("người nhận email CHƯA CHỐT", prompt, StringComparison.Ordinal);
        // Lần sinh đầu không có spec cũ ⇒ không để lại một tiêu đề trống.
        Assert.DoesNotContain("Current AI Design Spec preview", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("AI Design Spec hiện có", prompt, StringComparison.Ordinal);

        Assert.Contains("Cách đặc tả các dạng màn có trong bản thiết kế:\n- Màn dạng **nhập liệu nhiều bước**", prompt, StringComparison.Ordinal);
        Assert.Contains("Điểm lệch giữa bản thiết kế UX và bảng phân quyền", prompt, StringComparison.Ordinal);
        Assert.Contains("Vai «Bosch Electrician»", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void UserPrompt_KeepsPreviousSpec_WhenRegenerating()
    {
        var prompt = new RequirementPromptBuilder().BuildAiDesignSpec(
            new Project { Name = "PTW" }, "# Brief", currentAiDesignSpec: "# AI Design Spec\n## 1. Project Goal\nbản cũ");

        Assert.Contains("AI Design Spec hiện có của phiên bản này", prompt, StringComparison.Ordinal);
        Assert.Contains("bản cũ", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void SystemPrompt_OwnsTheRulesThatUsedToTrailEachBlock()
    {
        var prompt = ReadPrompt(SpecPromptKey);

        // Khối thông báo (trước là RequirementPromptBuilder.NotificationSection).
        Assert.Contains("người nhận: chưa chốt", prompt, StringComparison.Ordinal);
        Assert.Contains("- Người nhận email của từng sự kiện chưa chốt — đội Dev xác nhận với người dùng sau khi duyệt POC", prompt, StringComparison.Ordinal);
        // Đuôi của bảng báo cáo.
        Assert.Contains("chỉ là Ô ĐẾM", prompt, StringComparison.Ordinal);
        Assert.Contains("KHÔNG dựng bộ dữ liệu riêng cho báo cáo", prompt, StringComparison.Ordinal);
        // Đuôi của bảng luồng.
        Assert.Contains("luồng NGOẠI LỆ", prompt, StringComparison.Ordinal);
        // Đuôi của bảng phân quyền: vai nào vào được, nút nào ẩn với vai nào — nay nằm ở §6b/§6c do hệ thống chèn,
        // §6 không kể lại (một điều một chỗ nói); điều §6 vẫn phải viết là phạm vi dữ liệu thành hành vi lọc.
        Assert.Contains("Mục 6 KHÔNG kể lại vai nào vào được màn hay nút/hành động nào ẩn với vai nào", prompt, StringComparison.Ordinal);
        Assert.Contains("hành vi lọc thật", prompt, StringComparison.Ordinal);
        // Vị trí/độ nổi/điều kiện/form của từng hành động sống ở §6c, không chép vào §6.
        Assert.Contains("KHÔNG viết lại ở mục 6", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("btn-primary", prompt, StringComparison.Ordinal);
        // Khối điểm lệch mới: giữ bảng phân quyền, ghi từng điểm vào Assumptions.
        Assert.Contains("Điểm lệch giữa bản thiết kế UX và bảng phân quyền", prompt, StringComparison.Ordinal);
        Assert.Contains("KHÔNG tự cấp quyền để lấp chỗ lệch", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void SystemPrompt_LeavesNavigationToTheSystem_AndPatternGuidanceToItsOwnBlock()
    {
        var prompt = ReadPrompt(SpecPromptKey);

        Assert.Contains("(Hệ thống chèn từ bản thiết kế UX)", prompt, StringComparison.Ordinal);
        // Cách đặc tả riêng từng dạng màn đã sang ai-design-spec-patterns.v1.md — không còn nằm cố định ở đây.
        Assert.DoesNotContain("thư viện tra cứu", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("Màn dạng **lịch**", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void SystemPrompt_LeavesPermissionMatrixToTheSystem_AndKnowsAboutMultiPassGeneration()
    {
        var prompt = ReadPrompt(SpecPromptKey);

        // §6b do PermissionSpecSection dựng từ bảng phân quyền — prompt chỉ còn dòng giữ chỗ, không còn luật chép.
        Assert.Contains("(Hệ thống chèn từ bảng phân quyền)", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("MỖI ô có quyền là MỘT bullet", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("PM-n (<Tên màn hình>)", prompt, StringComparison.Ordinal);
        // Luật "vai vắng mặt = không có quyền, thành hành vi thật" vẫn sống — ở mục 6.
        Assert.Contains("vai không có mặt ở một dòng của bảng là vai KHÔNG được làm việc đó", prompt, StringComparison.Ordinal);
        // Lời dặn cuối prompt (lượt khung / lượt nhóm màn) thắng khung cho lượt đó.
        Assert.Contains("Lời dặn ở CUỐI prompt", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void ScreensInstruction_NamesExactlyTheBatch_AndAsksForUnnumberedHeadings()
    {
        var instruction = RequirementDocsService.ScreensInstruction(new[] { "Permit List", "LOTO Board" });

        Assert.Contains("2 MÀN", instruction, StringComparison.Ordinal);
        Assert.Contains("- Permit List\n- LOTO Board\n", instruction, StringComparison.Ordinal);
        Assert.Contains("`### <Tên màn>`", instruction, StringComparison.Ordinal);
        Assert.Contains("`screensMarkdown`", instruction, StringComparison.Ordinal);
        Assert.Contains("BR-n", instruction, StringComparison.Ordinal);
        // Không kể lại phần §6b/§6c đã nói; giả định cấp field trả ở trường riêng để vào §10.
        Assert.Contains("KHÔNG kể lại", instruction, StringComparison.Ordinal);
        Assert.Contains("`assumptions`", instruction, StringComparison.Ordinal);
        Assert.Contains("`assumptions`", RequirementDocsService.ScreensFormatReminder, StringComparison.Ordinal);
        Assert.Contains("(Hệ thống ghép đặc tả từng màn ở các lượt sau)", RequirementDocsService.SpecSkeletonInstruction, StringComparison.Ordinal);
    }

    [Fact]
    public void SpecBlock_OmitsNavigationTree_AndDesignRationale_ButKeepsJourneys()
    {
        var bp = new UxBlueprint
        {
            Tasks = { new UxTask { Id = "T-01", Name = "Create permit", Actors = { "Bosch PIC" } } },
            Screens =
            {
                new UxScreen
                {
                    Name = "Permit List", Pattern = UxPattern.List, Audience = { "Bosch PIC" },
                    Rationale = "lý do riêng của màn này",
                    Actions = { new UxAction { Task = "T-01", Label = "New Permit", Placement = UxPlacement.Toolbar } }
                }
            },
            Navigation = { new UxNavigation { Role = "Bosch PIC", Landing = "Permit List", Items = { new UxNavItem { Label = "Permit List", Screen = "Permit List" } } } },
            Journeys = { new UxJourney { Flow = "Xin giấy phép", Steps = { new UxJourneyStep { Actor = "Bosch PIC", Action = "New Permit", Screen = "Permit List" } } } }
        };

        var block = UxBlueprintRenderer.RenderSpecBlock(UxBlueprintBuilder.Parse(UxBlueprintBuilder.Serialize(bp)));

        Assert.NotNull(block);
        Assert.Contains("«New Permit»", block);
        Assert.Contains("Hành trình của từng luồng", block);
        Assert.DoesNotContain("Điều hướng theo vai", block);
        Assert.DoesNotContain("lý do riêng của màn này", block);
    }

    [Fact]
    public void DocumentFacts_KeepEveryPlatformFact_WithoutInterviewRules()
    {
        // Chỉ phần tới model — comment HTML đầu file (ghi chú cho người sửa) bị service cắt bỏ.
        var raw = ReadPrompt("BusinessAnalyst/organization-facts.v1.md");
        var facts = raw[(raw.IndexOf("-->", StringComparison.Ordinal) + 3)..];

        Assert.Contains("Đồng Nai", facts, StringComparison.Ordinal);
        Assert.Contains("EMAIL", facts, StringComparison.Ordinal);
        Assert.Contains("SSO", facts, StringComparison.Ordinal);
        Assert.Contains("COMPAS", facts, StringComparison.Ordinal);
        Assert.Contains("Admin", facts, StringComparison.Ordinal);
        // Admin chỉ vào bảng phân quyền khi bảng đã chốt có nó — tránh mâu thuẫn với "không thêm vai trò".
        Assert.Contains("khi bảng phân quyền đã chốt có vai đó", facts, StringComparison.Ordinal);
        // Luật của buổi phỏng vấn không thuộc về đây.
        Assert.DoesNotContain("`suggestions`", facts, StringComparison.Ordinal);
        Assert.DoesNotContain("chip", facts, StringComparison.OrdinalIgnoreCase);
    }

    private static string ReadPrompt(string promptKey)
    {
        var relative = promptKey.Replace('/', Path.DirectorySeparatorChar);

        var fromBin = Path.Combine(AppContext.BaseDirectory, "Prompts", relative);
        if (File.Exists(fromBin))
            return File.ReadAllText(fromBin);

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "Prompts", relative);
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
        }

        throw new FileNotFoundException("Không tìm thấy prompt " + promptKey + " từ " + AppContext.BaseDirectory);
    }
}
