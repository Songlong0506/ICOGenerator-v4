namespace ICOGenerator.Services.Common;

/// <summary>
/// Các phép cắt/ép chuỗi dùng khắp app: cắt cứng, cắt kèm dấu ba chấm, rút gọn về một dòng, lấy dòng đầu.
/// Trước đây mỗi file tự giữ một bản <c>private static Truncate/Clip/Shorten/OneLine</c> và chúng đã lệch nhau
/// (bản có chốt null, bản không; bản trim, bản không). Đặt tên theo HÀNH VI để chỗ gọi đọc ra ngay nó làm gì.
/// Chuẩn hoá để SO KHỚP chuỗi không ở đây: xem <c>RequirementText.Normalize</c> / <c>TextSimilarity.Normalize</c>.
/// </summary>
public static class TextClip
{
    /// <summary>Cắt cứng về tối đa <paramref name="max"/> ký tự, không thêm gì. <c>null</c> → chuỗi rỗng.</summary>
    public static string Clip(string? value, int max)
    {
        value ??= string.Empty;
        return value.Length > max ? value[..max] : value;
    }

    /// <summary>
    /// Dài hơn <paramref name="max"/> ký tự thì giữ <paramref name="max"/> ký tự đầu rồi nối <paramref name="suffix"/>
    /// (mặc định "…"); ngắn hơn thì giữ nguyên. <c>null</c> → chuỗi rỗng.
    /// </summary>
    public static string Ellipsize(string? value, int max, string suffix = "…")
    {
        value ??= string.Empty;
        return value.Length > max ? value[..max] + suffix : value;
    }

    /// <summary>Trích đoạn để hiển thị: trim, rỗng/khoảng trắng → <c>null</c>, dài thì <see cref="Ellipsize"/>.</summary>
    public static string? Excerpt(string? value, int max)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : Ellipsize(trimmed, max);
    }

    /// <summary>
    /// Nhãn ngắn một dòng cho log/thông báo: xuống dòng thành dấu cách, trim, và TỔNG độ dài (kể cả "…") không
    /// vượt <paramref name="max"/>.
    /// </summary>
    public static string Shorten(string? text, int max)
    {
        var one = (text ?? string.Empty).Replace('\n', ' ').Trim();
        return one.Length <= max ? one : one[..(max - 1)] + "…";
    }

    /// <summary>Chuỗi đã trim, hoặc <c>null</c> khi rỗng/toàn khoảng trắng — "ô để trống = chưa có giá trị".</summary>
    public static string? NullIfBlank(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Gộp MỌI cụm khoảng trắng (cả xuống dòng, tab) về một dấu cách và bỏ khoảng trắng hai đầu.</summary>
    public static string CollapseWhitespace(string? text)
        => string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Dòng đầu tiên (đã trim) — cắt ở <c>\r</c> hoặc <c>\n</c> đầu tiên. <c>null</c> → chuỗi rỗng.</summary>
    public static string FirstLine(string? text)
    {
        var value = (text ?? string.Empty).Trim();
        var newline = value.IndexOfAny(['\r', '\n']);
        return newline < 0 ? value : value[..newline].Trim();
    }
}
