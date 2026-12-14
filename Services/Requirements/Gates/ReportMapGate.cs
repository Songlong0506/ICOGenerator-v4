using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Domain;
using ICOGenerator.Services.Requirements.Coverage;
using ICOGenerator.Services.Requirements.Maps;
using ICOGenerator.Services.Requirements.Ux;

namespace ICOGenerator.Services.Requirements.Gates;

/// <summary>
/// Cổng TẤT ĐỊNH cho việc RÁP BẢNG BÁO CÁO / THỐNG KÊ — không phải cổng bày bảng: bảng này do
/// <see cref="ReportMapDraftService"/> ráp ngầm, người dùng không rà nó (xem ghi chú của service đó).
///
/// <para>
/// Mỗi báo cáo là một TÁC VỤ của bản thiết kế UX (<see cref="UxInventoryBuilder.ReportTasks"/>), kèm chỗ đứng
/// bảng này đã chốt (khối của màn tổng quan, ô đếm, hay màn riêng) — nên bảng này phải có mặt TRƯỚC lần thiết
/// kế đầu (<see cref="DesignPreparationService"/> ráp bù nó ngay trước lượt thiết kế).
/// </para>
///
/// <para>
/// Điều kiện mở, cả ba đều bắt buộc:
/// </para>
/// <list type="number">
///   <item><b>Chưa có bảng.</b></item>
///   <item><b>Luồng đã đủ rõ để ráp</b> (<see cref="FlowMapGate.CoverageReady"/>): thiếu vế này thì một nhóm
///   báo cáo lên <c>[RÕ]</c> sớm (người dùng kể nhu cầu báo cáo ngay lượt đầu) làm bảng được ráp khi phần còn
///   lại của buổi phỏng vấn chưa thành hình.</item>
///   <item><b>Nhóm «Báo cáo / thống kê» đã <c>[RÕ]</c></b> — bảng chỉ RÁP LẠI thứ người dùng đã chọn. Ráp
///   sớm hơn là để model tự nghĩ ra báo cáo, và mỗi dòng nó nghĩ ra là một màn hình người dùng chưa từng
///   đặt hàng.</item>
/// </list>
///
/// <para>
/// <b>Nhóm này được hỏi bằng CÂU HỎI</b> — BA đề xuất 2–4 báo cáo dưới dạng chip, người dùng tích cái cần
/// — nên hội thoại là đường đưa nhóm lên <c>[RÕ]</c>. <c>[KHÔNG ÁP DỤNG]</c> (người dùng nói rõ không cần
/// báo cáo nào) KHÔNG phải <c>[RÕ]</c> ⇒ cổng không bao giờ mở, và không có bảng nào được ráp cho một ứng
/// dụng thuần nhập liệu.
/// </para>
/// </summary>
public static class ReportMapGate
{
    /// <summary>Đã tới lúc ráp bảng báo cáo cho dự án này chưa.</summary>
    public static bool ShouldDraft(Project project)
        => ShouldDraft(project.RequirementCoverageMap, project.ReportMap);

    /// <summary>Bản thuần dữ liệu — để test và để gọi từ nơi không có entity.</summary>
    public static bool ShouldDraft(string? coverageMap, string? reportMapJson)
    {
        if (ReportMapBuilder.IsConfirmed(reportMapJson))
            return false;

        var items = CoverageMapParser.Parse(coverageMap);
        if (items.Count == 0)
            return false;

        return FlowMapGate.CoverageReady(items)
               && CoverageGroupState.IsClear(items, CoverageGroupKey.Reports);
    }
}
