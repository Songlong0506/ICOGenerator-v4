namespace ICOGenerator.Configuration;

/// <summary>
/// Cấu hình bước dựng POC — bind từ section <c>Poc</c> trong appsettings.
/// </summary>
public sealed class PocSettings
{
    public const string SectionName = "Poc";

    /// <summary>
    /// Cách lượt DỰNG MỚI tạo bản demo:
    /// <list type="bullet">
    /// <item><c>html</c> (mặc định) — model viết thẳng HTML của từng màn (<c>SetPocContent</c>/<c>AppendPocContent</c>).</item>
    /// <item><c>spec</c> — model viết ĐẶC TẢ MÀN HÌNH (<c>04_Implementation/poc-screens.json</c>: khối + dữ liệu mẫu),
    /// code dựng HTML tất định từ đặc tả + bản thiết kế UX (<c>PocSpecRenderer</c>). Cần bản thiết kế có màn hình;
    /// không có thì lượt đó tự lùi về <c>html</c>.</item>
    /// </list>
    /// Chỉ quyết định lượt dựng mới: vòng chỉnh sửa / chạy tiếp đi theo đúng định dạng bản demo đang có
    /// (có <c>poc-screens.json</c> ⇒ <c>spec</c>), nên đổi giá trị này không làm hỏng bản demo nào đang dở.
    /// </summary>
    public string Format { get; set; } = PocFormat.Html;

    public bool UsesScreenSpec => string.Equals(Format?.Trim(), PocFormat.Spec, StringComparison.OrdinalIgnoreCase);
}

public static class PocFormat
{
    public const string Html = "html";
    public const string Spec = "spec";
}
