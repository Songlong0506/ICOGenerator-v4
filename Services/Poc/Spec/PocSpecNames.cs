using ICOGenerator.Contracts.Requirements;

namespace ICOGenerator.Services.Poc.Spec;

/// <summary>
/// Tên dùng chung giữa bản demo, runtime của shell, đặc tả bàn giao và ô nhập: khoá trường, tên thực thể của engine
/// CRUD, id modal, giá trị của enum, số nhiều tiếng Anh. Một chỗ duy nhất để HTML, JSON dữ liệu mẫu và tài liệu bàn
/// giao gọi cùng một thứ bằng cùng một tên.
/// </summary>
public static class PocSpecNames
{
    /// <summary>Khoá của trường trong engine CRUD / thuộc tính data-field: camelCase của tên trường.</summary>
    public static string FieldKey(UxField field) => PocSpecModel.Camel(field.Name);

    /// <summary>Tên thực thể của engine CRUD cho một đối tượng.</summary>
    public static string Entity(UxObject obj) => PocSpecModel.Camel(obj.Name);

    public static string ModalId(UxObject obj) => PocSpecModel.Camel(obj.Name) + "FormModal";

    /// <summary>Các giá trị của trường enum: bỏ trống, cắt khoảng trắng, bỏ trùng (không phân biệt hoa thường).</summary>
    public static List<string> OptionsOf(UxField field) =>
        field.Options.Where(o => !string.IsNullOrWhiteSpace(o)).Select(o => o.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public static string Plural(string noun)
    {
        var n = noun.Trim();
        if (n.Length == 0) return n;
        if (n.EndsWith("s", StringComparison.OrdinalIgnoreCase) || n.EndsWith("data", StringComparison.OrdinalIgnoreCase)) return n;
        if (n.EndsWith("y", StringComparison.OrdinalIgnoreCase) && n.Length > 1 && !"aeiou".Contains(char.ToLowerInvariant(n[^2])))
            return n[..^1] + "ies";
        return n + "s";
    }
}
