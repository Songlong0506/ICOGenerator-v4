using ICOGenerator.Services.Common;
namespace ICOGenerator.Services.Requirements;

/// <summary>
/// Các phép biến đổi chuỗi mà luồng yêu cầu dùng đi dùng lại: chuẩn hóa để SO KHỚP, ép về một dòng, làm sạch tên mục.
/// Trước đây mỗi bảng chốt (<c>*MapBuilder</c>, <c>PermissionMatrixBuilder</c>) tự giữ một bản sao <c>private static</c>
/// giống hệt nhau — và chúng đã bắt đầu trôi lệch: ba bản có chốt null, ba bản không, nên cùng một dữ liệu
/// vào hai bảng khác nhau lại cho kết quả khớp/không khớp khác nhau. Gộp về một chỗ, lấy bản an toàn null.
///
/// Dùng qua <c>using static ICOGenerator.Services.Requirements.RequirementText;</c> để chỗ gọi giữ nguyên
/// tên ngắn <c>Normalize(...)</c> / <c>OneLine(...)</c>. Cắt độ dài thì gọi thẳng <see cref="TextClip.Clip"/>
/// (các bảng chốt <c>using static ICOGenerator.Services.Common.TextClip;</c> để vẫn viết <c>Clip(...)</c>).
/// </summary>
public static class RequirementText
{
    /// <summary>
    /// Dạng chuẩn để SO KHỚP hai chuỗi do người/LLM nhập: thường hóa, gộp mọi khoảng trắng (kể cả tab,
    /// xuống dòng) về một dấu cách, và bỏ dấu câu ở hai đầu. Không dùng để hiển thị.
    /// </summary>
    public static string Normalize(string? value)
        => string.Join(' ', (value ?? string.Empty).ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Trim(' ', '.', ',', ':', ';', '-', '–');

    /// <summary>
    /// Gộp về MỘT dòng. Các chuỗi này được nhúng vào bullet/blockquote Markdown: một ký tự xuống dòng là
    /// đủ để phần sau rơi ra ngoài khối và đọc như một đoạn văn riêng.
    /// </summary>
    public static string OneLine(string? value, string fallback = "")
    {
        if (string.IsNullOrWhiteSpace(value))
            return fallback;

        return string.Join(" ", value.Replace("\r", " ").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim())).Trim();
    }

    /// <summary>
    /// Tên một mục do model đặt (đối tượng dữ liệu, trường, màn, tác vụ…) đã làm sạch để lưu vào bản thiết kế:
    /// một dòng, gộp khoảng trắng, cắt ở <paramref name="max"/> ký tự.
    /// </summary>
    public static string CleanName(string? raw, int max)
        => TextClip.Clip(string.Join(' ', OneLine(raw).Split(' ', StringSplitOptions.RemoveEmptyEntries)), max).Trim();

    /// <summary>
    /// Danh sách tên đã làm sạch (<see cref="CleanName"/>): bỏ mục rỗng và mục trùng theo <see cref="Normalize"/>,
    /// giữ thứ tự xuất hiện, dừng ở <paramref name="cap"/> mục.
    /// </summary>
    public static List<string> CleanList(IEnumerable<string>? values, int cap, int max)
    {
        var result = new List<string>();
        foreach (var raw in values ?? Enumerable.Empty<string>())
        {
            var value = CleanName(raw, max);
            if (value.Length == 0 || result.Any(x => Normalize(x) == Normalize(value)))
                continue;
            result.Add(value);
            if (result.Count >= cap)
                break;
        }
        return result;
    }
}
