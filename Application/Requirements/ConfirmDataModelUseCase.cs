using System.Text.Json;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Localization;
using ICOGenerator.Services.Requirements.Ux;
using Microsoft.EntityFrameworkCore;
using static ICOGenerator.Services.Requirements.RequirementText;

namespace ICOGenerator.Application.Requirements;

/// <summary>
/// LƯU các trường dữ liệu người dùng vừa sửa ở popup «Bảng dữ liệu» vào bản thiết kế UX
/// (<c>Project.UxBlueprint</c>). Từ đó mọi bước sau đọc đúng một hợp đồng dữ liệu: bảng §6e của AI Design Spec
/// (<see cref="UxSpecSections"/>), form của POC và bảng/cột của bước Architecture.
///
/// <para>
/// Cùng khuôn với <see cref="ConfirmPermissionMatrixUseCase"/>: CHỈ lưu — không gọi LLM, không ghi lượt hội
/// thoại, trình duyệt không gửi tin nhắn nào tiếp vào khung chat.
/// </para>
///
/// <para><b>Server không tin bảng client gửi:</b></para>
/// <list type="bullet">
///   <item>Chỉ nhận trường cho đối tượng CÓ THẬT trong bản thiết kế — thêm/đổi tên đối tượng là việc của hội
///   thoại, không phải của bảng này.</item>
///   <item>Mọi trường qua <see cref="UxDataModelBuilder.Sanitize"/> (kiểu chuẩn, ràng buộc hợp kiểu, trần số
///   trường), rồi qua <see cref="UxDataModelLint"/>: còn lỗi (trùng tên, ô chọn thiếu lựa chọn, tham chiếu tới
///   đối tượng không có, khoảng giá trị ngược, đối tượng không còn trường nào) ⇒ KHÔNG lưu gì và trả câu gọi tên
///   đúng chỗ phải sửa.</item>
///   <item>Trường người dùng đổi được đánh dấu <see cref="UxField.EditedByUser"/>, trường họ xoá ghi vào
///   <see cref="UxObject.RemovedFields"/> (<see cref="UxDataModelBuilder.ApplyUserEdit"/>) — lượt mô hình dữ liệu
///   sau không viết đè, không thêm lại.</item>
/// </list>
///
/// <para>
/// Số ô nhập của một đối tượng vượt ngưỡng modal/màn riêng so với lúc màn được xếp
/// (<see cref="UxDataModelBuilder.LayoutShifted"/>) ⇒ vẫn lưu, kèm câu nhắc bấm "Write Requirement": cổng
/// <c>UxDesignGate</c> thấy độ lệch đó và lượt thiết kế xếp lại màn.
/// </para>
/// </summary>
public class ConfirmDataModelUseCase
{
    // Câu lỗi gộp tối đa từng ấy lỗi — đủ để người dùng sửa, không thành một bức tường chữ.
    public const int MaxErrorsShown = 3;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly AppDbContext _db;

    public ConfirmDataModelUseCase(AppDbContext db) => _db = db;

    /// <summary>
    /// <paramref name="Fields"/> = tổng số trường đã lưu (0 ⇒ không lưu gì). <paramref name="Error"/> khác rỗng ⇒
    /// câu hiện cạnh nút lưu. <paramref name="Notice"/> khác rỗng ⇒ đã lưu, kèm một việc người dùng nên làm tiếp.
    /// </summary>
    public sealed record Result(int Fields, string Error = "", string Notice = "");

    public async Task<Result> ExecuteAsync(Guid projectId, string? json, CancellationToken cancellationToken = default)
    {
        var project = await _db.Projects.FirstOrDefaultAsync(p => p.Id == projectId, cancellationToken);
        if (project == null)
            return new Result(0);

        var blueprint = UxBlueprintBuilder.Parse(project.UxBlueprint);
        if (blueprint.Objects.Count == 0)
            return new Result(0, Loc.T("ConfirmDataModelUseCase.NoBlueprint"));

        var submitted = Parse(json);
        if (submitted == null)
            return new Result(0, Loc.T("ConfirmDataModelUseCase.Invalid"));

        var outcome = Apply(blueprint, submitted);
        if (outcome.Error.Length > 0)
            return outcome;

        project.UxBlueprint = UxBlueprintBuilder.Serialize(blueprint);
        await _db.SaveChangesAsync(cancellationToken);
        return outcome;
    }

    /// <summary>
    /// Áp bảng người dùng gửi lên <paramref name="blueprint"/> (sửa tại chỗ) — tách khỏi DB để test như hàm thuần.
    /// Lỗi ⇒ <paramref name="blueprint"/> KHÔNG bị đụng tới.
    /// </summary>
    public static Result Apply(UxBlueprint blueprint, IReadOnlyList<UxObjectFieldsDraft> submitted)
    {
        IReadOnlyList<UxObjectDraft> objects = blueprint.Objects;
        var edits = new List<(UxObject Object, List<UxField> Fields)>();
        var errors = new List<string>();

        foreach (var obj in blueprint.Objects)
        {
            var entry = submitted.FirstOrDefault(e => Normalize(e?.Object) == Normalize(obj.Name));
            if (entry == null)
                continue; // đối tượng không có trong bảng gửi ⇒ giữ nguyên

            var raw = entry.Fields ?? new List<UxFieldDraft>();
            var cleaned = raw.Select(f => UxDataModelBuilder.Clean(f, objects)).OfType<UxField>().ToList();
            if (cleaned.Count == 0)
            {
                errors.Add(Loc.T("ConfirmDataModelUseCase.Empty", obj.Name));
                continue;
            }
            errors.AddRange(UxDataModelLint.CheckFields(obj.Name, cleaned, objects).Select(f => f.Message));
            edits.Add((obj, UxDataModelBuilder.Sanitize(raw, objects)));
        }

        if (errors.Count > 0)
            return new Result(0, Loc.T("ConfirmDataModelUseCase.Lint", string.Join(" ", errors.Take(MaxErrorsShown))));
        if (edits.Count == 0)
            return new Result(0, Loc.T("ConfirmDataModelUseCase.Invalid"));

        foreach (var (obj, fields) in edits)
            UxDataModelBuilder.ApplyUserEdit(obj, fields);

        var shifted = blueprint.Objects.Where(UxDataModelBuilder.LayoutShifted).Select(o => $"«{o.Name}»").ToList();
        var notice = shifted.Count > 0
            ? Loc.T("ConfirmDataModelUseCase.Relayout", string.Join(", ", shifted))
            : string.Empty;
        return new Result(blueprint.Objects.Sum(o => o.Fields.Count), Notice: notice);
    }

    private static List<UxObjectFieldsDraft>? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonSerializer.Deserialize<List<UxObjectFieldsDraft>>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
