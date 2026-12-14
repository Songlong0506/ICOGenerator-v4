using System.Text.RegularExpressions;

namespace ICOGenerator.Contracts.Requirements;

// Một ghi chú người dùng gắn vào MỘT đoạn trong bản xem trước Product Brief: đoạn được chọn (Quote) +
// điều cần sửa (Note). Gom các ghi chú này thành phản hồi để BA sửa lại brief (xem ReviseBriefFromNotesUseCase).
public class BriefNote
{
    // Đoạn văn user bôi đen trong brief (ngữ cảnh để BA biết sửa ở chỗ nào). Có thể rỗng nếu ghi chú chung.
    // Ghi chú bấm từ tab "Trực quan" thì Quote là nhãn của thẻ/bước được bấm (ScreenCardQuote, FlowStepQuote).
    public string Quote { get; set; } = "";

    // Điều cần sửa cho đoạn đó.
    public string Note { get; set; } = "";

    // Trích dẫn của ghi chú bấm từ THẺ MÀN HÌNH ở tab "Trực quan". Một dạng cố định vì ReviseBriefFromNotesUseCase
    // nhận ra nó (TryParseScreenCard) để chép ghi chú sang UxBlueprint.DesignNotes kèm tên màn — lời ghi chú trên
    // thẻ thường không tự nói tới "màn"/"nút" ("thiếu cột phòng ban"), mà góp ý về một màn là góp ý thiết kế.
    public static string ScreenCardQuote(string screenName) => $"Màn hình «{screenName.Trim()}»";

    public static bool TryParseScreenCard(string? quote, out string screenName)
    {
        var m = ScreenCardPattern.Match(quote ?? "");
        screenName = m.Success ? m.Groups[1].Value : "";
        return m.Success;
    }

    // Trích dẫn của ghi chú bấm từ MỘT BƯỚC của timeline luồng: đủ để BA tìm đúng bước trong mục «Luồng sử dụng
    // điển hình» mà không cần đoạn văn nào được bôi đen.
    public static string FlowStepQuote(string flowName, int stepNumber, string actor, string action) =>
        $"Luồng «{flowName.Trim()}», bước {stepNumber} — {actor.Trim()}: {action.Trim()}";

    // Trích dẫn của ghi chú bấm từ THẺ DỮ LIỆU (các trường của một đối tượng) ở tab "Trực quan". Ghi chú thành một
    // lượt hội thoại như mọi ghi chú khác; lượt mô hình dữ liệu (UxDataModelService) đọc hội thoại ở lần soạn sau.
    public static string DataObjectQuote(string objectName) => $"Dữ liệu «{objectName.Trim()}»";

    private static readonly Regex ScreenCardPattern = new(@"^\s*Màn hình «(.+?)»\s*$", RegexOptions.CultureInvariant);
}
