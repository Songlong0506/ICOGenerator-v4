using ICOGenerator.Contracts.Requirements;
using static ICOGenerator.Services.Requirements.RequirementText;

namespace ICOGenerator.Services.Requirements.Ux;

/// <summary>Mã luật của <see cref="UxDataModelLint"/> — ổn định để test, vòng phản biện và bảng dữ liệu bám vào.</summary>
public static class UxDataLintCode
{
    public const string ObjectWithoutFields = "object-without-fields";
    public const string DuplicateField = "duplicate-field";
    public const string EnumWithoutOptions = "enum-without-options";
    public const string UnknownReference = "unknown-reference";
    public const string InvalidRange = "invalid-range";
}

/// <summary>
/// Kiểm TẤT ĐỊNH mô hình dữ liệu. Mỗi luật là một chỗ dev/BA sẽ phải hỏi lại nếu nó lọt vào spec: hai ô cùng
/// tên, một ô chọn không có lựa chọn, một ô chọn bản ghi của đối tượng không tồn tại, một khoảng giá trị ngược.
/// Dùng ở hai nơi: vòng phản biện của <see cref="UxDataModelService"/> và lúc người dùng lưu bảng dữ liệu
/// (<c>ConfirmDataModelUseCase</c> từ chối lưu khi còn lỗi).
/// </summary>
public static class UxDataModelLint
{
    public const int MinEnumOptions = 2;

    public static List<UxFinding> Check(IReadOnlyList<UxObject> objects)
    {
        var findings = new List<UxFinding>();
        foreach (var obj in objects)
        {
            if (obj.Fields.Count == 0)
            {
                findings.Add(Error(UxDataLintCode.ObjectWithoutFields, obj.Name,
                    $"Đối tượng «{obj.Name}» chưa có trường dữ liệu nào."));
                continue;
            }
            findings.AddRange(CheckFields(obj.Name, obj.Fields, objects));
        }
        return findings;
    }

    /// <summary>Các luật trên danh sách trường của MỘT đối tượng (không gồm luật "chưa có trường").</summary>
    public static List<UxFinding> CheckFields(string objectName, IReadOnlyList<UxFieldDraft> fields, IReadOnlyList<UxObjectDraft> objects)
    {
        var findings = new List<UxFinding>();
        foreach (var dup in fields.GroupBy(f => Normalize(f.Name)).Where(g => g.Key.Length > 0 && g.Count() > 1))
        {
            findings.Add(Error(UxDataLintCode.DuplicateField, $"{objectName}.{dup.First().Name}",
                $"«{objectName}» có {dup.Count()} trường cùng tên «{dup.First().Name}»."));
        }

        foreach (var field in fields)
        {
            var subject = $"{objectName}.{field.Name}";
            if (field.Type == UxFieldType.Enum && field.Options.Count < MinEnumOptions)
                findings.Add(Error(UxDataLintCode.EnumWithoutOptions, subject,
                    $"Trường «{subject}» là ô chọn nhưng có dưới {MinEnumOptions} lựa chọn."));
            if (field.Type == UxFieldType.Reference && !KnownObject(objects, field.Reference))
                findings.Add(Error(UxDataLintCode.UnknownReference, subject,
                    string.IsNullOrWhiteSpace(field.Reference)
                        ? $"Trường «{subject}» chọn một bản ghi nhưng không nói của đối tượng nào."
                        : $"Trường «{subject}» trỏ tới «{field.Reference}» — không có đối tượng nào tên như vậy."));
            if (field.Min is { } min && field.Max is { } max && min > max)
                findings.Add(Error(UxDataLintCode.InvalidRange, subject,
                    $"Trường «{subject}» có giá trị nhỏ nhất ({min}) lớn hơn giá trị lớn nhất ({max})."));
        }
        return findings;
    }

    public static bool KnownObject(IReadOnlyList<UxObjectDraft> objects, string? name)
        => !string.IsNullOrWhiteSpace(name) && objects.Any(o => Normalize(o.Name) == Normalize(name));

    private static UxFinding Error(string code, string subject, string message)
        => new() { Code = code, Severity = UxSeverity.Error, Subject = subject, Message = message };
}
