using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Requirements;
using Xunit;
using ICOGenerator.Services.Requirements.Maps;
using ICOGenerator.Services.Requirements.Ux;

namespace ICOGenerator.Tests.Requirements;

// §6d của AI Design Spec là đường kịch bản nghiệm thu đi theo. Các ca dưới đây lấy từ spec PTW (2026-12-07):
// bước "EHS duyệt" của luồng việc hàn dẫn tới «Approve Permit» (nút không hiện với giấy phép hàn), luồng "bị từ
// chối" dừng ở Edit thiếu Resubmit, và "System: bấm «Show Expired Permits»".
public class UxJourneyAnalyzerTests
{
    private static UxBlueprint Blueprint() => new()
    {
        Tasks =
        {
            new UxTask { Id = "T-07", Name = "EHS duyệt đề nghị thường", Object = "Work Permit", Kind = UxTaskKind.Transition, Actors = { "EHS" }, FlowSteps = { "EHS duyệt" }, FromState = "Pending EHS Approval", ToState = "Active" },
            new UxTask { Id = "T-08", Name = "EHS duyệt đề nghị việc hàn", Object = "Work Permit", Kind = UxTaskKind.Transition, Actors = { "EHS" }, FlowSteps = { "EHS duyệt" }, FromState = "Pending EHS Approval", ToState = "Pending On-Site Confirmation" },
            new UxTask { Id = "T-11", Name = "Sửa đề nghị bị từ chối", Object = "Work Permit", Kind = UxTaskKind.Edit, Actors = { "Bosch PIC" }, FlowSteps = { "Sửa rồi gửi duyệt lại" }, FromState = "Rejected" },
            new UxTask { Id = "T-12", Name = "Gửi duyệt lại đề nghị đã sửa", Object = "Work Permit", Kind = UxTaskKind.Transition, Actors = { "Bosch PIC" }, FlowSteps = { "Sửa rồi gửi duyệt lại", "Gửi duyệt lại" }, FromState = "Rejected", ToState = "Pending Area Head Approval" },
            new UxTask { Id = "T-13", Name = "Trưởng ca duyệt thay trưởng bộ phận", Object = "Work Permit", Kind = UxTaskKind.Transition, Actors = { "Shift Leader" }, FlowSteps = { "Trưởng ca duyệt thay" }, FromState = "Pending Area Head Approval", ToState = "Pending EHS Approval" },
            new UxTask { Id = "T-14", Name = "Trưởng ca duyệt thay EHS", Object = "Work Permit", Kind = UxTaskKind.Transition, Actors = { "Shift Leader" }, FlowSteps = { "Trưởng ca duyệt thay" }, FromState = "Pending EHS Approval", ToState = "Active" },
            new UxTask { Id = "T-25", Name = "Xem giấy phép hết hạn", Object = "Work Permit", Kind = UxTaskKind.Browse, Actors = { "EHS" }, FlowSteps = { "Tự chuyển giấy phép sang Hết hạn" } }
        },
        Screens =
        {
            new UxScreen
            {
                Name = "Permit List", Pattern = UxPattern.List, Object = "Work Permit", Audience = { "Bosch PIC", "Shift Leader", "EHS" },
                Actions =
                {
                    new UxAction { Task = "T-11", Label = "Edit Permit", Placement = UxPlacement.Row },
                    new UxAction { Task = "T-12", Label = "Resubmit Permit", Placement = UxPlacement.Row },
                    new UxAction { Task = "T-13", Label = "Approve for Area Head", Placement = UxPlacement.Row },
                    new UxAction { Task = "T-25", Label = "Show Expired Permits", Placement = UxPlacement.Filter }
                }
            },
            new UxScreen
            {
                Name = "Permit Detail", Pattern = UxPattern.Detail, Object = "Work Permit", Audience = { "EHS", "Shift Leader" }, Entry = UxEntry.Drilldown,
                Actions =
                {
                    new UxAction { Task = "T-07", Label = "Approve Permit", Placement = UxPlacement.DetailHeader },
                    new UxAction { Task = "T-08", Label = "Approve Welding Permit", Placement = UxPlacement.DetailHeader },
                    new UxAction { Task = "T-14", Label = "Approve for EHS", Placement = UxPlacement.DetailHeader }
                }
            }
        }
    };

    private static string Flow(string name, params (string Actor, string Action)[] steps) => FlowMapBuilder.Serialize(new[]
    {
        new FlowMapRow
        {
            Name = name,
            Steps = steps.Select(s => new FlowMapStep { Actor = s.Actor, Action = s.Action }).ToList()
        }
    });

    private static List<string> Actions(string flowMap)
        => UxJourneyAnalyzer.Journeys(Blueprint(), flowMap).Single().Steps.Select(s => s.Action).ToList();

    [Fact]
    public void SharedStepText_PicksTheTaskVariantNamedLikeTheFlow()
    {
        Assert.Equal(new[] { "Approve Welding Permit" }, Actions(Flow("Giấy phép việc hàn", ("EHS", "EHS duyệt"))));
        Assert.Equal(new[] { "Approve Permit" }, Actions(Flow("Giấy phép thường", ("EHS", "EHS duyệt"))));
    }

    // Duyệt thường và duyệt việc hàn cùng trạng thái đầu: phương án thay thế, không nối thành hai bước.
    [Fact]
    public void AlternativeTasks_AreNotChained()
        => Assert.Single(Actions(Flow("Giấy phép việc hàn", ("EHS", "EHS duyệt"))));

    [Fact]
    public void EditThenSubmit_InOneFlowStep_BecomesTwoJourneySteps()
        => Assert.Equal(new[] { "Edit Permit", "Resubmit Permit" }, Actions(Flow("Đề nghị bị từ chối", ("Bosch PIC", "Sửa rồi gửi duyệt lại"))));

    [Fact]
    public void ChainedTransitions_InOneFlowStep_BecomeTwoJourneySteps()
        => Assert.Equal(new[] { "Approve for Area Head", "Approve for EHS" }, Actions(Flow("Ca đêm: duyệt thay", ("Shift Leader", "Trưởng ca duyệt thay"))));

    // Luồng đã có bước riêng cho thao tác được nối ⇒ không ra hai dòng y hệt liền nhau.
    [Fact]
    public void ChainedTaskAlsoListedAsOwnStep_IsNotDuplicated()
        => Assert.Equal(new[] { "Edit Permit", "Resubmit Permit" },
            Actions(Flow("Đề nghị bị từ chối", ("Bosch PIC", "Sửa rồi gửi duyệt lại"), ("Bosch PIC", "Gửi duyệt lại"))));

    [Fact]
    public void SystemStep_IsRenderedAsWhatTheSystemDoes_NotAClick()
    {
        var bp = Blueprint();
        bp.Journeys = UxJourneyAnalyzer.Journeys(bp, Flow("Giấy phép hết hạn", ("System", "Tự chuyển giấy phép sang Hết hạn")));

        var section = UxSpecSections.RenderJourneysSection(bp);

        Assert.Contains("  - System: Tự chuyển giấy phép sang Hết hạn — hệ thống tự làm", section);
        Assert.DoesNotContain("System: bấm", section);
    }

    // Sinh spec dùng hành trình tính lại từ bảng luồng, không phải bản lưu lúc thiết kế (chọn tác vụ theo cách cũ).
    [Fact]
    public void SpecSections_RecomputeJourneysFromTheFlowMap()
    {
        var bp = Blueprint();
        bp.Journeys = new List<UxJourney>
        {
            new() { Flow = "Giấy phép việc hàn", Steps = { new UxJourneyStep { Actor = "EHS", Step = "EHS duyệt", Action = "Approve Permit", Screen = "Permit Detail" } } }
        };
        const string spec = "# AI Design Spec\n## 6. Screens To Generate\n### 6.1. Permit List\n## 7. UI/UX Direction\n";

        var stale = UxSpecSections.Apply(spec, UxBlueprintBuilder.Serialize(bp));
        var fresh = UxSpecSections.Apply(spec, UxBlueprintBuilder.Serialize(bp), Flow("Giấy phép việc hàn", ("EHS", "EHS duyệt")));

        Assert.Contains("EHS: bấm «Approve Permit»", stale);
        Assert.Contains("EHS: bấm «Approve Welding Permit» ở Permit Detail", fresh);
    }

    // Khối prompt (model viết §6 theo nó) và §6d phải là CÙNG một hành trình — trước đây prompt đọc bản lưu lúc
    // thiết kế còn §6d tính lại, nên model viết §6 theo «Approve Permit» trong khi kịch bản nghiệm thu đi «Approve
    // Welding Permit».
    [Fact]
    public void SpecPromptBlock_AndSection6d_ShareTheRecomputedJourneys()
    {
        var bp = Blueprint();
        bp.Journeys = new List<UxJourney>
        {
            new() { Flow = "Giấy phép việc hàn", Steps = { new UxJourneyStep { Actor = "EHS", Step = "EHS duyệt", Action = "Approve Permit", Screen = "Permit Detail" } } }
        };

        var forSpec = UxSpecSections.ForSpec(UxBlueprintBuilder.Serialize(bp), Flow("Giấy phép việc hàn", ("EHS", "EHS duyệt")));
        var block = UxBlueprintRenderer.RenderSpecBlock(forSpec)!;
        var spec = UxSpecSections.Apply("# AI Design Spec\n## 6. Screens To Generate\n### 6.1. Permit List\n## 7. UI/UX Direction\n", forSpec);

        Assert.Contains("«Approve Welding Permit»", block[block.IndexOf("### Hành trình", StringComparison.Ordinal)..]);
        Assert.DoesNotContain("«Approve Permit»", block[block.IndexOf("### Hành trình", StringComparison.Ordinal)..]);
        Assert.Contains("EHS: bấm «Approve Welding Permit» ở Permit Detail", spec);
    }
}
