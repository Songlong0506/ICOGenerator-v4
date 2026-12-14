using ICOGenerator.Contracts.Poc;
using ICOGenerator.Contracts.Requirements;

namespace ICOGenerator.Services.Poc.Spec.Blocks;

/// <summary>
/// Đầu vào của luật RIÊNG một loại khối (<see cref="PocBlockModule.Validate"/>). Luật chung — loại hợp lệ, id trùng,
/// đối tượng có trong thiết kế, cột/trường/bộ lọc/nhóm là trường của đối tượng, đối tượng có dữ liệu — đã chạy trước
/// trong <see cref="PocSpecValidator"/>.
/// </summary>
internal sealed class PocBlockCheck
{
    public required PocSpecModel Model { get; init; }
    public required PocScreenSpec Spec { get; init; }
    public required UxScreen Screen { get; init; }
    public required PocBlock Block { get; init; }

    /// <summary>Đối tượng đã giải (của khối, hoặc của màn với khối cần đối tượng). <c>null</c> ⇒ không có.</summary>
    public UxObject? Object { get; init; }

    /// <summary>Tiền tố của câu báo: <c>screen 'X' block N ('id')</c>.</summary>
    public required string Where { get; init; }

    public required List<string> Errors { get; init; }
    public required List<string> Warnings { get; init; }

    /// <summary>Kiểm một phép đếm/tổng/trung bình: đối tượng, trường lọc, kiểu gộp, trường số.</summary>
    public void CheckMetric(string objectName, IEnumerable<string> whereFields, string aggregate, string field, string where)
    {
        var obj = Model.Object(objectName);
        if (obj == null)
        {
            Errors.Add($"{where}: object '{objectName}' is not in the design.");
            return;
        }
        foreach (var name in whereFields.Where(n => PocSpecModel.Field(obj, n) == null))
            Errors.Add($"{where}: filter field '{name}' is not a field of {obj.Name}.");
        var mode = aggregate.Trim().ToLowerInvariant();
        if (mode.Length > 0 && mode is not ("count" or "sum" or "avg"))
            Errors.Add($"{where}: aggregate must be count, sum or avg.");
        if (mode is "sum" or "avg" && PocSpecModel.Field(obj, field) is not { Type: UxFieldType.Number or UxFieldType.Money })
            Errors.Add($"{where}: {mode} needs a number or money 'field' of {obj.Name}.");
    }
}
