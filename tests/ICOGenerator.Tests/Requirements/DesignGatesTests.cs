using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Domain;
using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Requirements.Coverage;
using ICOGenerator.Services.Requirements.Gates;
using ICOGenerator.Services.Requirements.Ux;
using Xunit;

namespace ICOGenerator.Tests.Requirements;

// Các cổng TẤT ĐỊNH của phần thiết kế (FlowMapGate, UxDesignGate, ReportMapGate): cổng ráp bảng luồng ở bước "Write Requirement", cổng
// của bảng báo cáo BA ráp ngầm giữa buổi phỏng vấn, và cổng "bản thiết kế còn đúng không". Ba điều phải giữ:
//
//  1. Bảng luồng là việc của BA: ráp khi chưa có, ráp lại khi hội thoại có lượt mới — và KHÔNG ráp lại khi
//     không có gì mới (bấm lại nút không gọi model lần nào cho phần luồng).
//  2. Bảng báo cáo mượn điều kiện "luồng đã thành hình" nên không bao giờ được ráp khi luồng còn hở.
//  3. Bấm lại "Write Requirement" mà phạm vi không đổi thì KHÔNG thiết kế lại (UxDesignGate.IsStale).
public class DesignGatesTests
{
    // Bản đồ ở trạng thái CUỐI BUỔI: mọi nhóm áp dụng đã [RÕ].
    private static readonly string EverythingClear = CoverageMapFixture.Map("""
        - ★ Mục tiêu / bài toán: [RÕ] Lập kế hoạch đào tạo.
        - ★ Đối tượng người dùng & vai trò: [RÕ] HR Assistant lập, HOD HR duyệt.
        - ★ Chức năng & luồng nghiệp vụ chính: [RÕ] Tạo plan, submit theo quý.
        - Quy trình hiện tại & điểm khó: [RÕ] Làm tay trên Excel.
        - Luồng ngoại lệ & trường hợp đặc biệt: [RÕ] HOD từ chối thì Assistant sửa lại.
        - Dữ liệu / danh mục chính: [RÕ] Khóa học, người học, đơn vị.
        - Quy tắc nghiệp vụ & ràng buộc: [RÕ] Sĩ số tối đa 20.
        - Vòng đời & trạng thái: [RÕ] Nháp → Chờ duyệt → Đã duyệt.
        - Thông báo / nhắc nhở: [RÕ] Báo HOD khi submit.
        - Báo cáo / thống kê: [KHÔNG ÁP DỤNG] Chưa cần.
        - Quy mô sử dụng: [RÕ] Khoảng 200 người.
        """);

    // coverage = null ⇒ EverythingClear. Không đặt thẳng làm giá trị mặc định được nữa: bản đồ nay dựng
    // qua CoverageMapFixture nên nó không còn là hằng số biên dịch.
    private static Project ProjectWith(
        string? coverage = null,
        string? flowMap = null,
        string? blueprint = null,
        string? reportMap = null,
        string? permissionMatrix = null)
        => new()
        {
            RequirementCoverageMap = coverage ?? EverythingClear,
            FlowMap = flowMap,
            // Mặc định CHƯA thiết kế — đúng trạng thái của một dự án đang giữa buổi phỏng vấn.
            UxBlueprint = blueprint,
            ReportMap = reportMap,
            PermissionMatrix = permissionMatrix
        };

    private const string DraftedFlow = """
        [{"name":"Lập kế hoạch","kind":"luồng chính","role":"HR Assistant","steps":[
          {"actor":"HR Assistant","action":"Tạo kế hoạch quý","outcome":"Nháp"},
          {"actor":"HOD HR","action":"Duyệt kế hoạch","outcome":"Đã duyệt"}]}]
        """;

    // Bản thiết kế ĐÃ XONG: mọi tác vụ đã có chỗ, mọi bước luồng có tác vụ phụ trách.
    private static readonly string Designed = UxBlueprintBuilder.Serialize(new UxBlueprint
    {
        Version = 1,
        Tasks =
        {
            new UxTask { Id = "T-01", Name = "Tạo kế hoạch quý", FlowSteps = { "Tạo kế hoạch quý" }, Placed = true },
            new UxTask { Id = "T-02", Name = "Duyệt kế hoạch", FlowSteps = { "Duyệt kế hoạch" }, Placed = true },
            new UxTask { Id = "T-03", Name = "Báo cáo tiến độ đào tạo — để biết đơn vị nào chưa đạt", Kind = UxTaskKind.Report, Placed = true }
        },
        Screens =
        {
            new UxScreen { Id = "S-01", Name = "Training Plans", Actions = { new UxAction { Task = "T-01" }, new UxAction { Task = "T-02" }, new UxAction { Task = "T-03" } } }
        }
    });

    private const string ConfirmedReports =
        """[{"report":"Báo cáo tiến độ đào tạo","question":"để biết đơn vị nào chưa đạt","source":"Kế hoạch đào tạo","included":true}]""";

    // Bản đồ CUỐI BUỔI của một dự án CÓ báo cáo. EverythingClear để nhóm này ở [KHÔNG ÁP DỤNG] — đó là ca
    // "dự án không cần báo cáo nào", ca duy nhất mà bảng báo cáo không bao giờ được bày.
    private static readonly string ReportsClear = CoverageMapFixture.With(
        EverythingClear,
        "- Báo cáo / thống kê: [RÕ] Tiến độ đào tạo theo quý cho HOD.");

    private const string ConfirmedPermissions =
        """[{"taskId":"T-01","screen":"Training Plans","function":"Xem","grants":[{"role":"HOD HR","scope":"tất cả"}]}]""";

    // ==== CỔNG RÁP BẢNG LUỒNG ====

    // Chưa ráp lần nào ⇒ ráp. Đã ráp và hội thoại không có lượt mới ⇒ giữ nguyên bảng. Có lượt mới (trả lời
    // thêm, ghi chú trên Brief, góp ý POC — cả ba thành lượt người dùng) ⇒ ráp lại.
    [Fact]
    public void FlowMapGate_DraftsUntilDrafted_ThenOnlyWhenTheConversationGrows()
    {
        Assert.True(FlowMapGate.ShouldDraft(ProjectWith(), turnCount: 10));

        var drafted = ProjectWith(flowMap: DraftedFlow);
        drafted.FlowMapDraftedTurnCount = 10;
        Assert.False(FlowMapGate.ShouldDraft(drafted, turnCount: 10));
        Assert.True(FlowMapGate.ShouldDraft(drafted, turnCount: 11));
    }

    // Một cột FlowMap không đọc ra luồng nào (hỏng, hay mọi bước đã bị người dùng bỏ ở bảng cũ) là chưa có bảng:
    // con đếm lượt không được giữ nó lại.
    [Fact]
    public void FlowMapGate_DraftsAgainWhenTheStoredTableIsUnreadable()
    {
        var project = ProjectWith(flowMap: "not json");
        project.FlowMapDraftedTurnCount = 10;

        Assert.True(FlowMapGate.ShouldDraft(project, turnCount: 10));
    }

    // ==== CỔNG BẢNG BÁO CÁO ====

    // Ca "dự án không cần báo cáo nào": [KHÔNG ÁP DỤNG] KHÔNG phải [RÕ] ⇒ cổng không bao giờ mở. Thiếu lối
    // thoát này thì một ứng dụng thuần nhập liệu vẫn bị bày ra một bảng báo cáo rỗng ở cuối buổi.
    [Fact]
    public void ReportMapGate_StaysClosedWhenTheGroupIsNotApplicable()
    {
        Assert.False(ReportMapGate.ShouldDraft(EverythingClear, null));
    }

    // Và nó cũng đóng khi nhóm mới ở [MỘT PHẦN]: bảng này KHÔNG đi khai thác thay hội thoại. Bày sớm là bày
    // một bảng trống, tức bắt người dùng nghiệp vụ tự chẻ câu chuyện của họ thành bốn cột trước khi gõ được
    // chữ nào — thu về ít hơn cả cái ô kể tự do mà bảng thay thế.
    [Fact]
    public void ReportMapGate_StaysClosedWhileTheGroupIsOnlyPartlyAnswered()
    {
        var partial = CoverageMapFixture.With(
            EverythingClear,
            "- Báo cáo / thống kê: [MỘT PHẦN] Có cần báo cáo. còn thiếu: gồm những báo cáo nào");

        Assert.False(ReportMapGate.ShouldDraft(partial, null));
    }

    // Cổng báo cáo mượn điều kiện của cổng luồng: nhóm báo cáo lên [RÕ] sớm (người dùng kể nhu cầu báo cáo
    // ngay lượt đầu) không được làm bảng báo cáo được ráp khi luồng còn hở.
    [Fact]
    public void ReportMapGate_StaysClosedUntilTheFlowTakesShape()
    {
        var coverage = CoverageMapFixture.With(
            ReportsClear,
            "- ★ Đối tượng người dùng & vai trò: [MỘT PHẦN] còn thiếu: ai được xem.");

        Assert.False(ReportMapGate.ShouldDraft(coverage, null));
        Assert.True(ReportMapGate.ShouldDraft(ReportsClear, null));
    }

    // ==== "LUỒNG ĐÃ THÀNH HÌNH" (điều kiện mà cổng báo cáo mượn) ====

    // Chưa ai hỏi tới đường hỏng nào thì luồng chưa thành hình: phần ngoại lệ là nửa đắt nhất của bảng luồng.
    [Fact]
    public void FlowCoverage_IsNotReadyWhileExceptionsAreUnasked()
    {
        var coverage = CoverageMapFixture.With(
            EverythingClear,
            "- Luồng ngoại lệ & trường hợp đặc biệt: [CHƯA HỎI]");

        Assert.False(FlowMapGate.CoverageReady(CoverageMapParser.Parse(coverage)));
        Assert.True(FlowMapGate.CoverageReady(CoverageMapParser.Parse(EverythingClear)));
    }

    [Fact]
    public void FlowCoverage_IsNotReadyWhileTheMainFlowIsStillOpen()
    {
        var coverage = CoverageMapFixture.With(
            EverythingClear,
            "- ★ Chức năng & luồng nghiệp vụ chính: [MỘT PHẦN] còn thiếu: ai duyệt.");

        Assert.False(FlowMapGate.CoverageReady(CoverageMapParser.Parse(coverage)));
    }

    // ==== CỔNG "BẢN THIẾT KẾ CÒN ĐÚNG KHÔNG" (bước Write Requirement) ====

    // Chưa thiết kế lần nào ⇒ cũ. Đã thiết kế và hội thoại không có lượt mới ⇒ còn đúng: bấm lại nút không
    // gọi model lần nào cho phần thiết kế.
    [Fact]
    public void UxDesignGate_IsStale_UntilDesigned_ThenOnlyWhenTheConversationGrows()
    {
        Assert.True(UxDesignGate.IsStale(ProjectWith(flowMap: DraftedFlow), turnCount: 10));

        var designed = ProjectWith(coverage: ReportsClear, flowMap: DraftedFlow, reportMap: ConfirmedReports, blueprint: Designed);
        designed.UxDesignedTurnCount = 10;
        Assert.False(UxDesignGate.IsStale(designed, turnCount: 10));
        Assert.True(UxDesignGate.IsStale(designed, turnCount: 12));
    }

    // Phạm vi trôi ngay trên các bảng (không cần lượt hội thoại mới): một tác vụ chưa xếp chỗ, hay một bước
    // luồng mới chưa có tác vụ nào, hay bảng báo cáo đổi.
    [Fact]
    public void UxDesignGate_NeedsRedesign_WhenTheTablesDrift()
    {
        Assert.False(UxDesignGate.NeedsRedesign(Designed, DraftedFlow, ConfirmedReports));

        var drifted = UxBlueprintBuilder.Parse(Designed);
        drifted.Tasks.Add(new UxTask { Id = "T-04", Name = "Huỷ kế hoạch", Placed = false });
        Assert.True(UxDesignGate.NeedsRedesign(UxBlueprintBuilder.Serialize(drifted), DraftedFlow, ConfirmedReports));

        var newStep = DraftedFlow.Replace("]}]", ",{\"actor\":\"HR Assistant\",\"action\":\"Gửi kế hoạch cho nhân viên\",\"outcome\":\"\"}]}]");
        Assert.True(UxDesignGate.NeedsRedesign(Designed, newStep, ConfirmedReports));

        Assert.True(UxDesignGate.NeedsRedesign(Designed, DraftedFlow, null));
    }

    // Sau khi Brief đã duyệt thì chỉ PATCH — người dùng đã duyệt một tài liệu liệt kê các màn này.
    [Fact]
    public void UxDesignGate_Mode_PatchesOnlyAfterTheBriefWasApproved()
    {
        var project = ProjectWith(blueprint: Designed);
        Assert.Equal(UxDesignMode.Design, UxDesignGate.Mode(project));

        project.BriefApprovedTurnCount = 8;
        Assert.Equal(UxDesignMode.Patch, UxDesignGate.Mode(project));
    }

    // Bản đồ trống (dự án vừa tạo, hoặc vừa "New Chat") ⇒ luồng chưa thành hình. Fail-closed: bản đồ thiếu
    // dòng là bản đồ hỏng, không phải một nhóm đã xong.
    [Fact]
    public void FlowCoverage_IsNotReadyWithoutACoverageMap()
    {
        Assert.False(FlowMapGate.CoverageReady(CoverageMapParser.Parse("")));
    }
}
