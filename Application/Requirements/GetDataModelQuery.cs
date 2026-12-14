using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Services.Requirements.Ux;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.Requirements;

/// <summary>Một đối tượng nghiệp vụ trên popup «Bảng dữ liệu»: tên, mô tả và các trường theo thứ tự form.</summary>
public record DataModelObjectVm(string Name, string Description, bool IsCatalog, IReadOnlyList<UxField> Fields);

/// <summary>
/// ĐỌC mô hình dữ liệu đang lưu của dự án cho popup «Bảng dữ liệu» — popup mở từ nút dưới panel Tiến độ khai
/// thác, cạnh «Xem bảng phân quyền». Trường do lượt mô hình dữ liệu (<see cref="UxDataModelService"/>) soạn ở bước
/// "Write Requirement"; chưa bấm lần nào thì chưa có.
///
/// <para>
/// Đọc TƯƠI mỗi lần mở, từ đúng một nguồn — <c>Project.UxBlueprint</c> — vì cùng lý do với bảng phân quyền
/// (<see cref="GetPermissionMatrixQuery"/>): bản thiết kế có thể vừa được soạn lại ở vòng chạy nền.
/// </para>
/// </summary>
public class GetDataModelQuery
{
    private readonly AppDbContext _db;

    public GetDataModelQuery(AppDbContext db) => _db = db;

    /// <summary>
    /// <paramref name="Objects"/> rỗng khi chưa có bản thiết kế. <paramref name="Types"/> là bộ kiểu trường cố
    /// định (<see cref="UxFieldType.All"/>) cho ô chọn kiểu; <paramref name="MaxFields"/> là trần số trường một
    /// đối tượng mà server giữ khi lưu.
    /// </summary>
    public sealed record Result(List<DataModelObjectVm> Objects, IReadOnlyList<string> Types, int MaxFields);

    public async Task<Result> ExecuteAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        var json = await _db.Projects
            .AsNoTracking()
            .Where(p => p.Id == projectId)
            .Select(p => p.UxBlueprint)
            .FirstOrDefaultAsync(cancellationToken);

        return Build(json);
    }

    public static Result Build(string? blueprintJson)
    {
        var blueprint = UxBlueprintBuilder.Parse(blueprintJson);
        var objects = blueprint.Objects
            .Select(o => new DataModelObjectVm(o.Name, o.Description, o.IsCatalog, o.Fields))
            .ToList();
        return new Result(objects, UxFieldType.All, UxDataModelBuilder.MaxFields);
    }
}
