using System.Text.Json;
using ICOGenerator.Contracts.Requirements;

namespace ICOGenerator.Services.Poc;

/// <summary>
/// Danh sách VAI của bản demo — nguồn của khối VIEW AS ở cuối sidebar POC (xem
/// <see cref="PocTemplate.ReplaceRoles"/>). Vai lấy từ "§ 6b. Permission Matrix" của AI Design Spec và
/// do agent gửi kèm <c>SetPocContent</c>; mục menu / section khai báo <c>data-roles</c> theo đúng các
/// nhãn ở đây. POC không có backend nên KHÔNG dựng màn đăng nhập giả: người xem demo đổi vai tại chỗ.
/// </summary>
public static class PocRole
{
    /// <summary>Trần số vai của VIEW AS — bằng trần cột bảng phân quyền (<see cref="InterviewTableLimits"/>).</summary>
    public const int MaxRoles = InterviewTableLimits.MaxRoles;

    private const int MaxLabelLength = 40;

    /// <summary>
    /// Đọc tham số 'roles' của agent: mảng chuỗi, mảng object { "label" }, hoặc một chuỗi
    /// "Manager, HR" (kể cả khi cả mảng bị bọc thành chuỗi JSON — model hay double-encode). Mục hỏng
    /// bị bỏ qua chứ không ném, giữ đúng tinh thần tolerant của <see cref="PocNavItem.ParseList"/>.
    /// </summary>
    public static List<string> ParseList(JsonElement element)
    {
        var result = new List<string>();

        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                var raw = element.GetString() ?? string.Empty;
                if (raw.TrimStart().StartsWith('['))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(raw);
                        return ParseList(doc.RootElement);
                    }
                    catch (JsonException)
                    {
                        // không phải JSON thật — coi như danh sách phân cách bằng dấu phẩy
                    }
                }
                AddRange(result, SplitCsv(raw));
                break;

            case JsonValueKind.Array:
                foreach (var entry in element.EnumerateArray())
                {
                    if (entry.ValueKind == JsonValueKind.String)
                        AddRange(result, SplitCsv(entry.GetString() ?? string.Empty));
                    else if (entry.ValueKind == JsonValueKind.Object)
                        AddRange(result, SplitCsv(LabelOf(entry) ?? string.Empty));
                }
                break;
        }

        return result;
    }

    /// <summary>Tách "Manager, HR / HoD" thành từng nhãn vai — dùng cho cả 'roles' lẫn thuộc tính data-roles.</summary>
    public static List<string> SplitCsv(string? raw) =>
        (raw ?? string.Empty)
            .Split(new[] { ',', ';', '/', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Clean)
            .Where(x => x.Length > 0)
            .ToList();

    /// <summary>So khớp nhãn vai như shell làm (không phân biệt hoa thường / khoảng trắng thừa).</summary>
    public static string Key(string? label) => (label ?? string.Empty).Trim().ToLowerInvariant();

    /// <summary>
    /// Vai <paramref name="role"/> có mở được mục/màn khai báo <c>data-roles</c> = <paramref name="declared"/>
    /// không — đúng phép <c>roleAllows</c> của shell: không khai báo = mọi vai; khai báo VAI NỀN
    /// (<see cref="BaseRole"/>, Employee) = mọi vai, vì ai cũng là nhân viên.
    /// </summary>
    public static bool Allows(IReadOnlyList<string> declared, string role) =>
        declared.Count == 0 || declared.Any(r => Key(r) == Key(role) || BaseRole.Is(r));

    private static void AddRange(List<string> sink, IEnumerable<string> values)
    {
        foreach (var value in values)
        {
            if (sink.Count >= MaxRoles)
                return;
            if (value.Length > 0 && !sink.Any(x => Key(x) == Key(value)))
                sink.Add(value);
        }
    }

    private static string Clean(string raw)
    {
        var text = raw.Trim().Trim('"', '\'').Trim();
        return text.Length <= MaxLabelLength ? text : text[..MaxLabelLength].Trim();
    }

    // Khoá vai được ưu tiên theo thứ tự "role" > "label" > "title" > "name": một object kiểu
    // { "name": "Nguyen Van A", "role": "Manager" } phải ra VAI, không ra tên người.
    private static string? LabelOf(JsonElement obj)
    {
        foreach (var key in (string[])["role", "label", "title", "name"])
        {
            foreach (var prop in obj.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.String
                    && string.Equals(prop.Name, key, StringComparison.OrdinalIgnoreCase))
                    return prop.Value.GetString();
            }
        }
        return null;
    }
}
