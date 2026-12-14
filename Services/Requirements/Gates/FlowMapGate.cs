using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Domain;
using ICOGenerator.Services.Requirements.Coverage;
using ICOGenerator.Services.Requirements.Maps;
using ICOGenerator.Services.Requirements.Ux;

namespace ICOGenerator.Services.Requirements.Gates;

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
