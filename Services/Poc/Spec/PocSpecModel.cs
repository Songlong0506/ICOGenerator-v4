using System.Globalization;
using System.Text;
using System.Text.Json;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Requirements.Ux;

namespace ICOGenerator.Services.Poc.Spec;

/// <summary>
/// Cách đọc bản thiết kế UX mà bộ dựng POC từ đặc tả màn hình dùng chung (renderer, validator, bố cục mặc định):
/// tra đối tượng/màn/tác vụ theo tên, chọn trường khoá/tiêu đề/trạng thái của một đối tượng, các trường của form,
/// và định dạng một giá trị mẫu theo kiểu trường. Gom về một chỗ để renderer và validator không bao giờ hiểu khác
/// nhau thế nào là "trường trạng thái" hay "trường nhập được".
/// </summary>
public sealed class PocSpecModel
{
    public UxBlueprint Blueprint { get; }

    private readonly Dictionary<string, UxObject> _objects;
    private readonly Dictionary<string, UxScreen> _screens;
    private readonly Dictionary<string, UxTask> _tasks;

    public PocSpecModel(UxBlueprint blueprint)
    {
        Blueprint = blueprint;
        _objects = new Dictionary<string, UxObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in blueprint.Objects.Where(o => !string.IsNullOrWhiteSpace(o.Name)))
            _objects.TryAdd(o.Name.Trim(), o);
        _screens = new Dictionary<string, UxScreen>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in blueprint.Screens.Where(s => !string.IsNullOrWhiteSpace(s.Name)))
            _screens.TryAdd(s.Name.Trim(), s);
        _tasks = new Dictionary<string, UxTask>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in blueprint.Tasks.Where(t => !string.IsNullOrWhiteSpace(t.Id)))
            _tasks.TryAdd(t.Id.Trim(), t);
    }

    /// <summary>Bản thiết kế có đủ để dựng POC từ đặc tả không (có màn hình). Không ⇒ phải dùng đường HTML.</summary>
    public bool CanRender => Blueprint.Screens.Count > 0;

    public UxObject? Object(string? name) =>
        !string.IsNullOrWhiteSpace(name) && _objects.TryGetValue(name.Trim(), out var o) ? o : null;

    public UxScreen? Screen(string? name) =>
        !string.IsNullOrWhiteSpace(name) && _screens.TryGetValue(name.Trim(), out var s) ? s : null;

    public UxTask? Task(string? id) =>
        !string.IsNullOrWhiteSpace(id) && _tasks.TryGetValue(id.Trim(), out var t) ? t : null;

    public static UxField? Field(UxObject obj, string? name) =>
        string.IsNullOrWhiteSpace(name)
            ? null
            : obj.Fields.FirstOrDefault(f => string.Equals(f.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Trường TRẠNG THÁI của đối tượng có vòng đời: trường enum tên "Status"/"State", hoặc trường enum có lựa chọn
    /// trùng các trạng thái của đối tượng. null ⇒ đối tượng không có trạng thái để tô badge / lọc hành động <c>when</c>.
    /// </summary>
    public static UxField? StatusField(UxObject obj)
    {
        var named = obj.Fields.FirstOrDefault(f =>
            f.Name.Trim().Equals("Status", StringComparison.OrdinalIgnoreCase)
            || f.Name.Trim().Equals("State", StringComparison.OrdinalIgnoreCase));
        if (named != null)
            return named;
        if (obj.States.Count == 0)
            return null;
        return obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.Enum
            && f.Options.Count > 0
            && f.Options.Count(o => obj.States.Contains(o, StringComparer.OrdinalIgnoreCase)) * 2 >= f.Options.Count);
    }

    /// <summary>
    /// Trường KHOÁ hiển thị của bản ghi (mã): trường hệ thống có định dạng mã, rồi trường tên kết thúc bằng
    /// "ID"/"Code"/"No", rồi trường đầu tiên. Là <c>data-id</c> của dòng và dòng chính của ô hai dòng.
    /// </summary>
    public static UxField? KeyField(UxObject obj)
    {
        if (obj.Fields.Count == 0)
            return null;
        return obj.Fields.FirstOrDefault(f => f.System && !string.IsNullOrWhiteSpace(f.Format))
               ?? obj.Fields.FirstOrDefault(f => EndsWithAny(f.Name, "ID", "Code", "No", "No.", "Number", "Mã"))
               ?? obj.Fields[0];
    }

    /// <summary>Trường TÊN của bản ghi (dòng phụ của ô hai dòng): trường văn bản đầu tiên khác trường khoá.</summary>
    public static UxField? TitleField(UxObject obj)
    {
        var key = KeyField(obj);
        return obj.Fields.FirstOrDefault(f => f != key && f.Type == UxFieldType.Text && !f.System)
               ?? obj.Fields.FirstOrDefault(f => f != key && f.Type == UxFieldType.Text);
    }

    /// <summary>Trường xuất hiện trên form tạo/sửa: trường người dùng nhập + trường tính ra (chỉ đọc). Trường hệ thống tự điền thì không.</summary>
    public static IEnumerable<UxField> FormFields(UxObject obj) => obj.Fields.Where(f => !f.System);

    /// <summary>Cột mặc định của bảng: khoá (+ tên trong cùng ô), trạng thái, và vài trường ngắn — tối đa 5 cột dữ liệu.</summary>
    public static List<string> DefaultColumns(UxObject obj)
    {
        var columns = new List<string>();
        var key = KeyField(obj);
        var title = TitleField(obj);
        var status = StatusField(obj);
        if (key != null) columns.Add(key.Name);
        foreach (var f in obj.Fields)
        {
            if (columns.Count >= 4) break;
            if (f == key || f == title || f == status || f.Type is UxFieldType.LongText or UxFieldType.File) continue;
            columns.Add(f.Name);
        }
        if (status != null) columns.Add(status.Name);
        return columns;
    }

    /// <summary>Đối tượng có được quản lý bằng engine CRUD của shell không: danh mục, hoặc đối tượng không có vòng đời.</summary>
    public bool IsCrudManaged(UxObject obj) =>
        obj.IsCatalog || (obj.States.Count == 0 && !Blueprint.Tasks.Any(t =>
            SameName(t.Object, obj.Name) && t.Kind == UxTaskKind.Transition));

    /// <summary>Các màn hình có hành động tạo/sửa đối tượng bằng một trang riêng (form: page) — đích của pocNavigate.</summary>
    public UxScreen? FormScreenFor(UxObject obj) =>
        Blueprint.Screens.FirstOrDefault(s => SameName(s.Object, obj.Name)
            && s.Pattern is UxPattern.Form or UxPattern.Wizard);

    /// <summary>Màn chi tiết (drilldown) của đối tượng, nếu thiết kế có.</summary>
    public UxScreen? DetailScreenFor(UxObject obj) =>
        Blueprint.Screens.FirstOrDefault(s => SameName(s.Object, obj.Name) && s.Pattern == UxPattern.Detail);

    /// <summary>Các vai của bản demo theo thứ tự cây điều hướng; vai nền (Employee) đứng đầu vì là vai mở demo.</summary>
    public List<string> Roles()
    {
        var roles = Blueprint.Navigation
            .Select(n => (n.Role ?? string.Empty).Trim())
            .Where(r => r.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var baseRole = roles.FirstOrDefault(BaseRole.Is);
        if (baseRole != null)
        {
            roles.Remove(baseRole);
            roles.Insert(0, baseRole);
        }
        return roles;
    }

    public static bool SameName(string? a, string? b) =>
        string.Equals((a ?? string.Empty).Trim(), (b ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase);

    private static bool EndsWithAny(string name, params string[] suffixes) =>
        suffixes.Any(s => name.Trim().EndsWith(s, StringComparison.OrdinalIgnoreCase)
                          && (name.Trim().Length == s.Length || !char.IsLetter(name.Trim()[^(s.Length + 1)])));

    // ---- giá trị mẫu ----

    /// <summary>Giá trị thô (chuỗi) của một trường trong bản ghi mẫu; thiếu ⇒ "".</summary>
    public static string Raw(IReadOnlyDictionary<string, JsonElement> record, string field)
    {
        foreach (var (k, v) in record)
        {
            if (!string.Equals(k.Trim(), field.Trim(), StringComparison.OrdinalIgnoreCase))
                continue;
            return v.ValueKind switch
            {
                JsonValueKind.String => v.GetString() ?? string.Empty,
                JsonValueKind.Number => v.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                JsonValueKind.Array => string.Join(", ", v.EnumerateArray().Select(e =>
                    e.ValueKind == JsonValueKind.String ? e.GetString() : e.GetRawText())),
                JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
                _ => v.GetRawText()
            };
        }
        return string.Empty;
    }

    public static decimal? Number(string raw) =>
        decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;

    /// <summary>Chữ hiển thị (chưa encode) của một giá trị theo kiểu trường: tiền/số có phân cách nghìn, bool Yes/No.</summary>
    public static string Display(UxField? field, string raw)
    {
        if (raw.Length == 0 || field == null)
            return raw;
        switch (field.Type)
        {
            case UxFieldType.Money:
            case UxFieldType.Number:
                var n = Number(raw);
                if (n == null) return raw;
                var text = n.Value.ToString(n.Value == decimal.Truncate(n.Value) ? "#,0" : "#,0.##", CultureInfo.InvariantCulture);
                return field.Type == UxFieldType.Money && field.Format.Length > 0 && field.Format.Length <= 4
                    ? text + " " + field.Format
                    : text;
            case UxFieldType.Bool:
                return raw is "true" or "True" or "1" or "yes" or "Yes" ? "Yes" : "No";
            default:
                return raw;
        }
    }

    /// <summary>Id an toàn cho thuộc tính HTML (chữ thường, số, gạch nối) từ một tên bất kỳ.</summary>
    public static string Slug(string? text)
    {
        var normalized = (text ?? string.Empty).Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        var dash = false;
        foreach (var ch in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
                continue;
            var c = ch == 'đ' || ch == 'Đ' ? 'd' : char.ToLowerInvariant(ch);
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                sb.Append(c);
                dash = false;
            }
            else if (!dash && sb.Length > 0)
            {
                sb.Append('-');
                dash = true;
            }
        }
        var slug = sb.ToString().Trim('-');
        return slug.Length == 0 ? "x" : slug;
    }

    /// <summary>Tên đối tượng dạng camelCase cho id phần tử (vd "Leave Request" → "leaveRequest").</summary>
    public static string Camel(string? text)
    {
        var parts = Slug(text).Split('-', StringSplitOptions.RemoveEmptyEntries);
        var sb = new StringBuilder(parts[0]);
        foreach (var p in parts.Skip(1))
            sb.Append(char.ToUpperInvariant(p[0])).Append(p[1..]);
        if (char.IsDigit(sb[0]))
            sb.Insert(0, 'x');
        return sb.ToString();
    }
}
