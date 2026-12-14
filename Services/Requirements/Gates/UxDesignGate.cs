using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Domain;
using ICOGenerator.Services.Requirements.Coverage;
using ICOGenerator.Services.Requirements.Maps;
using ICOGenerator.Services.Requirements.Ux;

namespace ICOGenerator.Services.Requirements.Gates;

/// <summary>
/// Cổng TẤT ĐỊNH của lượt THIẾT KẾ UX (<see cref="UxDesignService.PrepareAsync"/>). Lượt thiết kế không chạy
/// trong buổi phỏng vấn mà ở bước "Write Requirement" (<see cref="DesignPreparationService"/>), SAU cổng
/// readiness và SAU lượt ráp luồng (<see cref="FlowMapGate"/>) — tức khi mọi nhóm áp dụng đã <c>[RÕ]</c> và mọi
/// nguồn tác vụ (bảng luồng, bảng báo cáo) đã ngã ngũ. Cổng này vì vậy không còn hỏi "đã tới lúc chưa" mà chỉ hỏi "bản đang lưu còn đúng không".
///
/// <para>
/// <b>Bản thiết kế đang lưu CŨ</b> (<see cref="IsStale"/>) khi: chưa thiết kế lần nào; hội thoại có lượt mới
/// kể từ lần thiết kế gần nhất (<c>Project.UxDesignedTurnCount</c>) — lượt mới có thể kể thêm việc; hoặc phạm
/// vi trôi ngay trên các bảng (<see cref="NeedsRedesign"/>: bước luồng chưa tác vụ nào nhận, bộ tác vụ báo
/// cáo lệch bảng báo cáo, tác vụ chưa xếp chỗ, số ô nhập của một đối tượng đã vượt ngưỡng modal/màn riêng so với lúc xếp màn); hoặc bản thiết kế chưa có mô hình dữ liệu
/// (<see cref="MissingDataModel"/> — có đối tượng chưa có trường: dự án thiết kế trước khi có lượt mô hình dữ liệu, hoặc lượt đó lỗi lần trước). Không cũ ⇒ bấm lại nút không gọi model lần nào cho phần thiết
/// kế.
/// </para>
/// </summary>
public static class UxDesignGate
{
    /// <summary>Bản thiết kế đang lưu có cần dựng lại/bổ sung trước khi soạn Brief không.</summary>
    public static bool IsStale(Project project, int turnCount)
        => !UxBlueprintBuilder.IsDesigned(project.UxBlueprint)
           || turnCount > project.UxDesignedTurnCount
           || NeedsRedesign(project.UxBlueprint, project.FlowMap, project.ReportMap)
           || MissingDataModel(project.UxBlueprint);

    /// <summary>
    /// Bản thiết kế có đối tượng CHƯA có trường dữ liệu nào — spec sẽ thiếu bảng trường (§6e) của đối tượng đó và
    /// form trên POC phải tự đoán. Chạy lại lượt chuẩn bị thì lượt mô hình dữ liệu bổ sung (danh mục không đổi thì
    /// không thiết kế lại màn hình).
    /// </summary>
    public static bool MissingDataModel(string? blueprintJson)
        => UxBlueprintBuilder.Parse(blueprintJson).Objects.Any(o => o.Fields.Count == 0);

    /// <summary>Phạm vi đã trôi so với bản thiết kế đang lưu chưa — đọc thuần trên các bảng, không cần model.</summary>
    public static bool NeedsRedesign(string? blueprintJson, string? flowMapJson, string? reportMapJson)
    {
        var bp = UxBlueprintBuilder.Parse(blueprintJson);
        if (bp.Tasks.Any(t => !t.Placed))
            return true;
        // Người dùng sửa bảng dữ liệu tới mức dạng form/màn phải đổi (modal ↔ trang riêng).
        if (bp.Objects.Any(UxDataModelBuilder.LayoutShifted))
            return true;
        if (UxInventoryBuilder.UncoveredSteps(bp.Tasks, flowMapJson).Count > 0)
            return true;

        var wanted = UxInventoryBuilder.ReportTasks(reportMapJson).Select(t => RequirementText.Normalize(t.Name)).ToHashSet();
        var have = bp.Tasks.Where(t => t.Kind == UxTaskKind.Report).Select(t => RequirementText.Normalize(t.Name)).ToHashSet();
        return !wanted.SetEquals(have);
    }

    /// <summary>
    /// Chế độ của lượt: sau khi người dùng đã DUYỆT một Product Brief (liệt kê các màn của bản thiết kế) thì
    /// chỉ PATCH — giữ cấu trúc, xếp chỗ phần mới; trước đó thì thiết kế tự do.
    /// </summary>
    public static string Mode(Project project)
        => project.BriefApprovedTurnCount > 0 && UxBlueprintBuilder.IsDesigned(project.UxBlueprint)
            ? UxDesignMode.Patch
            : UxDesignMode.Design;
}
