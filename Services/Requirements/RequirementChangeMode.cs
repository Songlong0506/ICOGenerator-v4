using ICOGenerator.Services.Requirements.Documents;

namespace ICOGenerator.Services.Requirements;

/// <summary>
/// Quy tắc TẤT ĐỊNH chọn hình dạng ngữ cảnh cho một lượt chat BA: PHỎNG VẤN (<c>requirement-chat.v4.md</c>
/// + bản đồ bao phủ + các bảng đã có + bối cảnh tổ chức đầy đủ + toàn bộ hội thoại chưa gộp) hay YÊU CẦU
/// THAY ĐỔI (<c>requirement-change.v1.md</c> + Brief đã duyệt + tóm tắt + mục lục màn hình + các lượt sau
/// mốc duyệt).
///
/// <para>
/// Vì sao có chế độ thứ hai: sau khi người dùng Approve một Product Brief, mọi lượt chat là một yêu cầu
/// THAY ĐỔI trên bản đã ký, không còn là buổi phỏng vấn. Prompt phỏng vấn (~100.000 ký tự: lượt mở đầu,
/// xin file, hỏi hiện tại rồi cải tiến, đề xuất ý tưởng, ngân sách lượt…) gần như không còn luật nào áp
/// dụng, còn bản đồ bao phủ và các bảng đã có chỉ chở lại đúng điều Brief đã ghi. Đo trên log BAChat
/// 2026-11-20 (lượt người dùng xin thêm màn hình Tòa nhà/Khu vực sau POC): 97k token prompt, trong khi bản
/// Brief đã duyệt — thứ DUY NHẤT nói được "điều này đã có hay chưa" — lại không có mặt.
/// </para>
///
/// <para>
/// Điều kiện: có Brief ĐÃ DUYỆT và mốc duyệt (<c>Project.BriefApprovedTurnCount</c>) đã đóng — thiếu một
/// là về chế độ phỏng vấn như cũ.
/// </para>
///
/// <para>
/// Các lượt soạn ngầm (bản đồ bao phủ, phạm vi màn hình, bảng phân quyền) và mọi chốt chặn sau lời gọi
/// model chạy Y HỆT ở cả hai chế độ — chế độ chỉ đổi thứ được GỬI cho model chat.
/// </para>
/// </summary>
public static class RequirementChangeMode
{
    /// <summary>
    /// Lượt này dùng ngữ cảnh "yêu cầu thay đổi": đã có Brief đã duyệt và mốc duyệt. Cũng chính là điều kiện
    /// để gộp phần hội thoại trước mốc vào tóm tắt — bản đã duyệt chở nó.
    /// </summary>
    public static bool IsActive(ProjectDocumentLookup.ApprovedDocument? approvedBrief, int briefApprovedTurnCount)
        => approvedBrief != null && briefApprovedTurnCount > 0;
}
