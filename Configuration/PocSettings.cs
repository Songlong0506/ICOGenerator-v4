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
    /// <item><c>spec</c> (mặc định) — model viết ĐẶC TẢ MÀN HÌNH (<c>04_Implementation/poc-screens.json</c>: khối + dữ
    /// liệu mẫu), code dựng HTML tất định từ đặc tả + bản thiết kế UX (<c>PocSpecRenderer</c>) và có gói bàn giao cho
    /// dev/BA. Cần bản thiết kế có màn hình; không có thì lượt đó tự lùi về <c>html</c>.</item>
    /// <item><c>html</c> — model viết thẳng HTML của từng màn (<c>SetPocContent</c>/<c>AppendPocContent</c>). Giữ làm
    /// đường lùi (dự án chưa có bản thiết kế UX) và để tắt định dạng spec nếu cần.</item>
    /// </list>
    /// Chỉ quyết định lượt dựng mới: vòng chỉnh sửa / chạy tiếp đi theo đúng định dạng bản demo đang có
    /// (có <c>poc-screens.json</c> ⇒ <c>spec</c>), nên bản demo HTML đã có vẫn được sửa dưới dạng HTML.
    /// </summary>
    public string Format { get; set; } = PocFormat.Spec;

    public bool UsesScreenSpec => string.Equals(Format?.Trim(), PocFormat.Spec, StringComparison.OrdinalIgnoreCase);
}

public static class PocFormat
{
    public const string Html = "html";
    public const string Spec = "spec";
}
