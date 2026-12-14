using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Domain;
using ICOGenerator.Services.Requirements.Coverage;
using ICOGenerator.Services.Requirements.Maps;
using ICOGenerator.Services.Requirements.Ux;

namespace ICOGenerator.Services.Requirements.Gates;

/// <summary>
/// Đọc trạng thái một nhóm của bản đồ bao phủ cho các cổng phần thiết kế. Nhận ra nhóm bằng KHOÁ
/// (<see cref="CoverageGroupKey"/>) chứ không bằng nhãn: nhãn là chữ người dùng đọc, đổi theo ngôn ngữ.
/// Nhóm không có mặt trong bản đồ ⇒ false (fail-closed): bản đồ thiếu dòng là bản đồ hỏng, không phải một
/// nhóm đã xong.
/// </summary>
internal static class CoverageGroupState
{
    /// <summary>Nhóm đã <c>[RÕ]</c>.</summary>
    public static bool IsClear(IReadOnlyList<CoverageMapItem> items, string key)
        => Find(items, key)?.Status == CoverageStatus.Clear;

    /// <summary>Nhóm đã được CHẠM TỚI: <c>[RÕ]</c> hoặc <c>[KHÔNG ÁP DỤNG]</c>.</summary>
    public static bool IsSettled(IReadOnlyList<CoverageMapItem> items, string key)
    {
        var status = Find(items, key)?.Status;
        return status is CoverageStatus.Clear or CoverageStatus.NotApplicable;
    }

    private static CoverageMapItem? Find(IReadOnlyList<CoverageMapItem> items, string key)
        => items.FirstOrDefault(x => x.Key == key);
}

/// <summary>
/// Cổng TẤT ĐỊNH của lượt RÁP BẢNG LUỒNG (<see cref="FlowMapDraftService"/>) — bước đầu của phần thiết kế ở
/// "Write Requirement", vì mọi thứ sau đều trỏ về bước luồng (mỗi tác vụ của bản thiết kế UX có ô "phục vụ bước
/// nào", mỗi dòng phân quyền đứng trên một tác vụ).
///
/// <para>
/// <b>Bảng luồng không còn là một bảng người dùng chốt.</b> Thực tế chạy thử: người dùng nào tới bảng luồng
/// cũng bấm gửi ngay, không sửa ô nào — một cổng rà soát bị bấm qua, tệ hơn không có cổng vì nó đóng dấu "đã
/// duyệt" lên bản BA tự hiểu. Định nghĩa có bao nhiêu luồng chính, bao nhiêu ngoại lệ là việc của BA; người dùng
/// cung cấp yêu cầu trong hội thoại (BA hỏi, đào ngoại lệ, đề xuất quy trình tối ưu cho họ gật). Chỗ họ đọc và
/// đính chính luồng là mục «Luồng sử dụng điển hình» của Product Brief và bản demo.
/// </para>
///
/// <para>
/// <b>Bảng đang lưu CŨ</b> (<see cref="ShouldDraft(Project, int)"/>) khi chưa ráp lần nào, hoặc hội thoại có lượt
/// mới kể từ lần ráp gần nhất (<c>Project.FlowMapDraftedTurnCount</c>) — lượt mới có thể kể thêm, đổi hay bỏ
/// một bước (kể cả ghi chú trên bản xem trước Brief và góp ý POC gửi về Requirement: cả hai vào hội thoại thành
/// một lượt người dùng). Không cũ ⇒ bấm lại nút không gọi model lần nào cho phần luồng.
/// </para>
/// </summary>
public static class FlowMapGate
{
    /// <summary>Bảng luồng đang lưu có cần ráp (lại) trước phần thiết kế không.</summary>
    public static bool ShouldDraft(Project project, int turnCount)
        => !FlowMapBuilder.IsDrafted(project.FlowMap) || turnCount > project.FlowMapDraftedTurnCount;

    /// <summary>
    /// Hội thoại đã đủ để ráp luồng chưa: «Chức năng &amp; luồng nghiệp vụ chính» và «Đối tượng người dùng &amp;
    /// vai trò» <c>[RÕ]</c>, «Luồng ngoại lệ» đã được CHẠM TỚI (<c>[RÕ]</c> hoặc <c>[KHÔNG ÁP DỤNG]</c>).
    ///
    /// <para>
    /// Lượt ráp luồng không cần đọc điều kiện này — nó chạy sau cổng readiness, khi mọi nhóm đã xong. Nó tồn tại
    /// cho <see cref="ReportMapGate"/>: bảng báo cáo được ráp GIỮA buổi phỏng vấn, và chỉ khi luồng đã thành
    /// hình — thiếu vế này thì một nhóm báo cáo lên <c>[RÕ]</c> sớm (người dùng kể nhu cầu báo cáo ngay lượt đầu)
    /// làm báo cáo được ráp khi phần còn lại của buổi chưa có gì.
    /// </para>
    /// </summary>
    internal static bool CoverageReady(IReadOnlyList<CoverageMapItem> items)
        => CoverageGroupState.IsClear(items, CoverageGroupKey.MainFlow)
           && CoverageGroupState.IsClear(items, CoverageGroupKey.Roles)
           && CoverageGroupState.IsSettled(items, CoverageGroupKey.Exceptions);
}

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
/// cáo lệch bảng báo cáo, tác vụ chưa xếp chỗ). Không cũ ⇒ bấm lại nút không gọi model lần nào cho phần thiết
/// kế.
/// </para>
/// </summary>
public static class UxDesignGate
{
    /// <summary>Bản thiết kế đang lưu có cần dựng lại/bổ sung trước khi soạn Brief không.</summary>
    public static bool IsStale(Project project, int turnCount)
        => !UxBlueprintBuilder.IsDesigned(project.UxBlueprint)
           || turnCount > project.UxDesignedTurnCount
           || NeedsRedesign(project.UxBlueprint, project.FlowMap, project.ReportMap);

    /// <summary>Phạm vi đã trôi so với bản thiết kế đang lưu chưa — đọc thuần trên các bảng, không cần model.</summary>
    public static bool NeedsRedesign(string? blueprintJson, string? flowMapJson, string? reportMapJson)
    {
        var bp = UxBlueprintBuilder.Parse(blueprintJson);
        if (bp.Tasks.Any(t => !t.Placed))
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
