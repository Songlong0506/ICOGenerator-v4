namespace ICOGenerator.Contracts.Requirements;

// Kết quả MỘT lượt viết đặc tả màn hình của AI Design Spec (mục đích BAAiDesignSpecScreens): chỉ các khối
// `### <Tên màn>` của đúng nhóm màn được giao, không phải cả spec. Có bản thiết kế UX thì spec sinh thành
// một lượt KHUNG (BAAiDesignSpecResult, mọi mục trừ thân từng màn của §6) cộng các lượt này chạy song song;
// app đánh số `### 6.n.` và ghép vào §6 (SpecScreenAssembler). Lý do tách: gateway đệm cả câu trả lời và cắt
// kết nối ở ~8 phút, mà thời gian nằm ở OUTPUT — §6 là phần dài nhất của spec.
//
// Hình dạng PHẲNG như BAAiDesignSpecResult: một chuỗi Markdown ở cấp ngoài cùng, không mảng object lồng —
// object lồng là chỗ model viết nhầm bằng cú pháp thẻ tham số của lời gọi tool.
public class BAAiDesignSpecScreensResult
{
    public string AssistantMessage { get; set; } = "";

    // Markdown các khối màn, mỗi khối mở bằng `### <Tên màn đúng như bản thiết kế>` (không số — app đánh số).
    public string ScreensMarkdown { get; set; } = "";
}
