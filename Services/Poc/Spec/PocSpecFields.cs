using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using ICOGenerator.Contracts.Requirements;

namespace ICOGenerator.Services.Poc.Spec;

/// <summary>
/// Một ô nhập của form, dựng từ ĐÚNG một trường của bảng trường (§ 6e): loại ô theo kiểu trường, dấu * và
/// <c>required</c>, <c>maxlength</c>/<c>min</c>/<c>max</c>, câu báo lỗi của thiết kế trong <c>.invalid-feedback</c>,
/// đơn vị tiền ở <c>input-group-text</c>, trường tính ra thì chỉ đọc kèm cách tính. Trước đây các luật này là chữ
/// trong prompt và mỗi form model viết lại một kiểu; giờ là code, một chỗ.
/// </summary>
public static class PocSpecFields
{
    public static string Render(
        PocSpecModel model,
        UxObject obj,
        UxField field,
        string idPrefix,
        Func<UxObject, List<IReadOnlyDictionary<string, JsonElement>>> records)
    {
        var name = PocSpecRenderer.FieldKey(field);
        var id = idPrefix + "-" + name;
        var computed = field.Formula.Trim().Length > 0;
        var required = field.Required && !computed;
        var wide = field.Type is UxFieldType.LongText or UxFieldType.File;
        var sb = new StringBuilder();
        sb.Append("<div class=\"").Append(wide ? "col-12" : "col-md-6").Append("\">");

        if (field.Type == UxFieldType.Bool)
        {
            sb.Append("<div class=\"form-check form-switch mt-md-4\"><input class=\"form-check-input\" type=\"checkbox\" role=\"switch\" id=\"").Append(id)
              .Append("\" name=\"").Append(name).Append('"').Append(computed ? " disabled" : string.Empty).Append("><label class=\"form-check-label\" for=\"")
              .Append(id).Append("\">").Append(E(field.Name)).Append("</label></div></div>");
            return sb.ToString();
        }

        sb.Append("<label class=\"form-label\" for=\"").Append(id).Append("\">").Append(E(field.Name));
        if (required)
            sb.Append(" <span class=\"text-danger\">*</span>");
        sb.Append("</label>");

        var attrs = new StringBuilder();
        attrs.Append(" id=\"").Append(id).Append("\" name=\"").Append(name).Append('"');
        if (required) attrs.Append(" required");
        if (computed) attrs.Append(" readonly tabindex=\"-1\"");
        if (field.MaxLength is > 0 && field.Type is UxFieldType.Text or UxFieldType.LongText)
            attrs.Append(" maxlength=\"").Append(field.MaxLength.Value).Append('"');
        if (field.Type is UxFieldType.Number or UxFieldType.Money)
        {
            if (field.Min != null) attrs.Append(" min=\"").Append(field.Min.Value.ToString(CultureInfo.InvariantCulture)).Append('"');
            if (field.Max != null) attrs.Append(" max=\"").Append(field.Max.Value.ToString(CultureInfo.InvariantCulture)).Append('"');
            attrs.Append(" step=\"any\"");
        }
        var pattern = Pattern(field);
        if (pattern.Length > 0)
            attrs.Append(" pattern=\"").Append(E(pattern)).Append('"');
        var describedBy = id + "-error";
        attrs.Append(" aria-describedby=\"").Append(describedBy).Append(computed ? " " + id + "-hint" : string.Empty).Append('"');

        switch (field.Type)
        {
            case UxFieldType.LongText:
                sb.Append("<textarea class=\"form-control\" rows=\"3\"").Append(attrs).Append("></textarea>");
                break;
            case UxFieldType.Money:
                var unit = field.Format.Trim();
                sb.Append("<div class=\"input-group has-validation\"><input type=\"number\" class=\"form-control text-end\"").Append(attrs).Append('>');
                if (unit.Length is > 0 and <= 4)
                    sb.Append("<span class=\"input-group-text\">").Append(E(unit)).Append("</span>");
                sb.Append(Feedback(field, describedBy)).Append("</div>");
                AppendHint(sb, field, id, computed);
                sb.Append("</div>");
                return sb.ToString();
            case UxFieldType.Number:
                sb.Append("<input type=\"number\" class=\"form-control text-end\"").Append(attrs).Append('>');
                break;
            case UxFieldType.Date:
                sb.Append("<input type=\"date\" class=\"form-control\"").Append(attrs).Append('>');
                break;
            case UxFieldType.DateTime:
                sb.Append("<input type=\"datetime-local\" class=\"form-control\"").Append(attrs).Append('>');
                break;
            case UxFieldType.File:
                sb.Append("<input type=\"file\" class=\"form-control\"").Append(attrs).Append('>');
                break;
            case UxFieldType.Enum:
            case UxFieldType.Reference:
            case UxFieldType.User:
                sb.Append("<select class=\"form-select\"").Append(attrs).Append(SelectSource(model, field)).Append("><option value=\"\">Select ")
                  .Append(E(field.Name.ToLowerInvariant())).Append("…</option>");
                foreach (var option in Options(model, obj, field, records))
                    sb.Append("<option>").Append(E(option)).Append("</option>");
                sb.Append("</select>");
                break;
            default:
                var type = field.Format.Trim().Equals("email", StringComparison.OrdinalIgnoreCase) ? "email"
                    : field.Format.Trim().Equals("phone", StringComparison.OrdinalIgnoreCase) ? "tel"
                    : "text";
                sb.Append("<input type=\"").Append(type).Append("\" class=\"form-control\"").Append(attrs).Append('>');
                break;
        }
        sb.Append(Feedback(field, describedBy));
        AppendHint(sb, field, id, computed);
        sb.Append("</div>");
        return sb.ToString();
    }

    private static void AppendHint(StringBuilder sb, UxField field, string id, bool computed)
    {
        if (computed)
            sb.Append("<div class=\"form-text\" id=\"").Append(id).Append("-hint\">Calculated: ").Append(E(field.Formula)).Append("</div>");
        else if (field.Format.Trim().Length > 4 && field.Type is UxFieldType.Text)
            sb.Append("<div class=\"form-text\">").Append(E(field.Format)).Append("</div>");
    }

    private static string Feedback(UxField field, string id) =>
        "<div class=\"invalid-feedback\" id=\"" + id + "\">" + E(ErrorMessage(field)) + "</div>";

    /// <summary>Câu báo lỗi của trường: câu của thiết kế, rỗng thì câu mặc định theo ràng buộc.</summary>
    public static string ErrorMessage(UxField field)
    {
        if (field.ErrorMessage.Trim().Length > 0)
            return field.ErrorMessage.Trim();
        if (field.Type is UxFieldType.Number or UxFieldType.Money && (field.Min != null || field.Max != null))
            return field.Min != null && field.Max != null
                ? $"{field.Name} must be between {Num(field.Min.Value)} and {Num(field.Max.Value)}."
                : field.Min != null ? $"{field.Name} must be at least {Num(field.Min.Value)}." : $"{field.Name} must be at most {Num(field.Max!.Value)}.";
        if (field.MaxLength is > 0)
            return $"{field.Name} is required and must be at most {field.MaxLength} characters.";
        return field.Type is UxFieldType.Enum or UxFieldType.Reference or UxFieldType.User
            ? $"Please select {Article(field.Name)} {field.Name.ToLowerInvariant()}."
            : $"Please enter {Article(field.Name)} {field.Name.ToLowerInvariant()}.";
    }

    // Mẫu nhập chỉ cho các định dạng máy hiểu chắc chắn; định dạng mô tả bằng lời ("8 digits") đi vào form-text.
    private static string Pattern(UxField field)
    {
        if (field.Type != UxFieldType.Text)
            return string.Empty;
        var f = field.Format.Trim().ToLowerInvariant();
        var digits = System.Text.RegularExpressions.Regex.Match(f, @"^(\d+)\s*digits?$");
        return digits.Success ? $"\\d{{{digits.Groups[1].Value}}}" : string.Empty;
    }

    private static string SelectSource(PocSpecModel model, UxField field)
    {
        if (field.Type != UxFieldType.Reference)
            return string.Empty;
        var target = model.Object(field.Reference);
        if (target == null || !model.IsCrudManaged(target))
            return string.Empty;
        var label = PocSpecModel.TitleField(target) ?? PocSpecModel.KeyField(target);
        return label == null ? string.Empty
            : " data-crud-options=\"" + E(PocSpecRenderer.Entity(target) + ":" + PocSpecRenderer.FieldKey(label)) + "\"";
    }

    private static IEnumerable<string> Options(
        PocSpecModel model, UxObject obj, UxField field,
        Func<UxObject, List<IReadOnlyDictionary<string, JsonElement>>> records)
    {
        if (field.Type == UxFieldType.Enum)
            return field.Options.Where(o => !string.IsNullOrWhiteSpace(o)).Select(o => o.Trim()).Distinct(StringComparer.OrdinalIgnoreCase);
        if (field.Type == UxFieldType.Reference && model.Object(field.Reference) is { } target)
        {
            var label = PocSpecModel.TitleField(target) ?? PocSpecModel.KeyField(target);
            return label == null ? Array.Empty<string>()
                : records(target).Select(r => PocSpecModel.Raw(r, label.Name)).Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);
        }
        return records(obj).Select(r => PocSpecModel.Raw(r, field.Name)).Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static string Article(string noun) =>
        noun.Length > 0 && "aeiouAEIOU".Contains(noun[0]) ? "an" : "a";

    private static string Num(decimal d) => d.ToString("#,0.##", CultureInfo.InvariantCulture);

    private static string E(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);
}
