namespace ICOGenerator.Contracts.Requirements;

// Kết quả chấm hình ảnh POC của agent UI/UX (vision): mỗi phần tử issues/warnings là một câu mô tả
// khiếm khuyết BỐ CỤC/DỮ LIỆU MẪU nhìn thấy trên ảnh chụp — thứ mà audit tĩnh và self-test không thấy
// (màn hình trống, layout vỡ, bảng tràn, chữ đè, sai ngôn ngữ UI). Xem PocVisualReviewer.
public class PocVisualReviewResult
{
    // Lỗi phải sửa: màn hình trống trơn/thiếu dữ liệu mẫu, layout vỡ rõ rệt, sai ngôn ngữ so với spec.
    public List<PocVisualFinding> Issues { get; set; } = new();

    // Điểm nên cải thiện nhưng không chặn (khoảng cách chưa cân, màu chưa nhất quán…).
    public List<PocVisualFinding> Warnings { get; set; } = new();

    // Điểm thiết kế theo thang của một senior designer, mỗi màn một dòng (xem poc-visual-review.v1.md).
    public List<PocVisualScore> Scores { get; set; } = new();
}

// Điểm 1–5 của một màn theo bốn tiêu chí của thang chấm. Điểm tổng do code tính (trung bình bốn tiêu chí),
// không lấy số model tự cộng.
public class PocVisualScore
{
    public string Screen { get; set; } = "";

    // Thứ bậc thị giác: mắt đi đúng thứ tự (tiêu đề → số/hành động chính → nội dung), một hành động chính.
    public int Hierarchy { get; set; }

    // Căn lề và lưới: mép trái thẳng hàng, khoảng cách đều theo một nhịp.
    public int Alignment { get; set; }

    // Mật độ: đủ thông tin cho người dùng nghiệp vụ mà không chật, không loãng.
    public int Density { get; set; }

    // Nhất quán: cùng loại thành phần trông và hành xử như nhau giữa các màn.
    public int Consistency { get; set; }

    // Một câu: điều kéo điểm xuống nhiều nhất và cách sửa (rỗng nếu màn đạt chuẩn).
    public string Note { get; set; } = "";
}

// Một phát hiện gắn với màn hình cụ thể để agent Developer biết sửa ở đâu.
public class PocVisualFinding
{
    // Nhãn màn hình (data-view) nơi thấy vấn đề; rỗng nếu vấn đề chung toàn app.
    public string Screen { get; set; } = "";

    // Mô tả ngắn, cụ thể, tự đứng được — nói rõ thấy gì và cần sửa thành gì.
    public string Detail { get; set; } = "";
}
