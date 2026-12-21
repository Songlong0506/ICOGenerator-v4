using System.Text.Json;
using System.Text.RegularExpressions;
using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;
using static ICOGenerator.Services.Poc.Spec.PocSpecNames;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>
/// Cách hai khối hiện trường (<c>station</c> — trạm làm việc ở line, <c>display</c> — màn treo tường) đọc một đối tượng
/// mà bản thiết kế không gọi là "line" hay "máy": màu theo QUY ƯỚC ANDON, trường "vào trạng thái này lúc nào", và vài
/// con số lớn đáng nhìn từ xa. Gom một chỗ để trạm và TV không bao giờ tô cùng một trạng thái hai màu khác nhau;
/// <c>scripts/kit-shopfloor.js</c> không đoán lại — nó đọc màu và khoá trường mà khối ghi sẵn.
/// </summary>
internal static class PocShopfloor
{
    /// <summary>Asset của shell mà cả hai khối cần (runtime cập nhật thẻ/ô, đồng hồ, chọn bản ghi, chế độ TV).</summary>
    internal static readonly string[] Assets = { "scripts/kit-shopfloor.js", "styles/kit-shopfloor.css" };

    // Andon: chạy = xanh lá (khác badge chung, nơi "Running" là đang thực hiện — xanh dương), dừng/hỏng/leo thang =
    // đỏ, chờ/đổi mã/chờ QC = vàng. Còn lại theo bảng màu chung của badge.
    private static readonly Regex Running = new(@"\b(run|running|producing|in production|operating|normal|ok)\b|đang chạy|sản xuất",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Màu (<see cref="PocStatusTone"/>) của một trạng thái trên trạm/TV.</summary>
    internal static string Tone(string? state)
    {
        var tone = PocStatusTone.Of(state);
        if (tone == PocStatusTone.Danger)
            return tone;
        return Running.IsMatch(state ?? string.Empty) ? PocStatusTone.Success : tone;
    }

    /// <summary>Màu của MỌI trạng thái của đối tượng — runtime tô lại thẻ/ô khi bản ghi chuyển trạng thái.</summary>
    internal static Dictionary<string, string> Tones(UxObject obj)
    {
        var states = obj.States.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToList();
        if (PocSpecModel.StatusField(obj) is { } status)
            states.AddRange(OptionsOf(status).Where(o => !states.Contains(o, StringComparer.OrdinalIgnoreCase)));
        return states.Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(s => s, Tone, StringComparer.OrdinalIgnoreCase);
    }

    private static readonly Regex SinceName = new(@"\b(since|changed|change|start|started|stopped|status|updated|last)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Trường ngày giờ "vào trạng thái hiện tại lúc nào" — gốc của đồng hồ "Stopped 12 min": <c>start</c> khai báo, không
    /// thì trường ngày giờ đầu tiên có tên nói về thời điểm đổi trạng thái (Status Since, Stopped At, Last Changed…).
    /// <c>null</c> ⇒ không có đồng hồ.
    /// </summary>
    internal static UxField? Since(PocBlock block, UxObject obj) =>
        (PocSpecModel.Field(obj, block.Start) is { Type: UxFieldType.DateTime or UxFieldType.Date } declared ? declared : null)
        ?? obj.Fields.FirstOrDefault(f => f.Type == UxFieldType.DateTime && SinceName.IsMatch(f.Name));

    /// <summary>
    /// Các con số lớn trên thẻ/ô: <c>fields</c> (hoặc <c>columns</c>) khai báo, không thì tối đa <paramref name="max"/>
    /// trường số / tham chiếu / lựa chọn ngắn — trừ tên, mã, trạng thái và trường đồng hồ (đã hiện riêng).
    /// </summary>
    internal static List<UxField> Facts(PocBlock block, UxObject obj, int max)
    {
        var declared = (block.Fields.Count > 0 ? block.Fields : block.Columns)
            .Select(n => PocSpecModel.Field(obj, n)).OfType<UxField>().ToList();
        var shown = new[] { PocSpecModel.KeyField(obj), PocSpecModel.TitleField(obj), PocSpecModel.StatusField(obj), Since(block, obj) }
            .Concat(PocSpecModel.CaptionFields(obj)).OfType<UxField>().ToHashSet();
        if (declared.Count > 0)
            return declared.Where(f => !shown.Contains(f)).Take(max).ToList();
        return obj.Fields
            .Where(f => !shown.Contains(f) && !f.System && f.Type is UxFieldType.Number or UxFieldType.Reference or UxFieldType.Enum or UxFieldType.Text)
            .OrderBy(f => f.Type == UxFieldType.Number ? 0 : f.Type == UxFieldType.Reference ? 1 : 2)
            .Take(max).ToList();
    }

    /// <summary>Tên gọi một bản ghi trên thẻ/ô: tiêu đề, không thì mã / nhãn ghép.</summary>
    internal static string Name(UxObject obj, IReadOnlyDictionary<string, JsonElement> record)
    {
        var title = PocSpecModel.TitleField(obj);
        var name = title != null ? PocSpecModel.Raw(record, title.Name) : string.Empty;
        return name.Trim().Length > 0 ? name : PocSpecModel.Caption(obj, record);
    }

    /// <summary>
    /// Cấu hình cho runtime (<c>data-shopfloor</c>): màu từng trạng thái, khoá trường tên / đồng hồ / các con số, nên
    /// <c>kit-shopfloor.js</c> vẽ lại đúng như bộ dựng mà không đoán trường nào là gì.
    /// </summary>
    internal static string Config(UxObject obj, PocBlock block, IReadOnlyList<UxField> facts) =>
        JsonSerializer.Serialize(new
        {
            tones = Tones(obj),
            title = PocSpecModel.TitleField(obj) is { } t ? FieldKey(t) : null,
            since = Since(block, obj) is { } s ? FieldKey(s) : null,
            facts = facts.Select(f => new { key = FieldKey(f), label = f.Name }).ToList()
        });
}
