namespace ICOGenerator.Contracts.Requirements;

// Kết quả vòng SỬA spec sau đối chiếu Brief ↔ Spec: chỉ các phần CẦN THÊM, không phải toàn bộ spec. Vòng sửa
// từng bắt model xuất lại cả spec — output dài nhất tuyến (ca CMMS: 74k token, 5,7 phút) chỉ để bổ sung vài
// màn hình/quy tắc bị thiếu, và đủ dài để gateway cắt giữa chừng. App ghép các phần này vào đúng mục bằng
// SpecSectionPatcher (tất định), nên phần đã đúng của spec không bao giờ bị model viết lại.
public class BAAiDesignSpecPatch
{
    public string AssistantMessage { get; set; } = "";

    public List<SpecSectionAddition> Additions { get; set; } = new();
}

public class SpecSectionAddition
{
    // Tiêu đề mức 2 của mục nhận phần thêm, chép đúng như trong spec (vd "## 6. Screens To Generate").
    // App khớp theo SỐ mục ("6", "8", "6b") nên model đổi chữ của tiêu đề vẫn ghép đúng chỗ. Hoặc "BR-n": phần thêm
    // thành dòng thụt lề dưới rule đã có — đường bổ sung một quy tắc Brief mà không đẻ BR trùng.
    public string Section { get; set; } = "";

    // Markdown nối vào CUỐI mục đó, đúng khuôn của các phần tử cùng loại đã có trong mục (### 6.n …, - BR-n …).
    public string Markdown { get; set; } = "";
}
