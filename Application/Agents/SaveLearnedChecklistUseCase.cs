using ICOGenerator.Data;
using ICOGenerator.Domain.Enums;

namespace ICOGenerator.Application.Agents;

/// <summary>
/// Ghi lại thao tác của người quản trị trên một bucket checklist: bật/tắt từng bài học, sửa lời văn của
/// mục, xóa hẳn một mục, hoặc tắt cả bucket.
///
/// <para>
/// TẮT (giữ mục lại) chứ không xóa là mặc định có chủ ý: mục đã tắt vừa bật lại được, vừa được gửi cho
/// vòng harvest sau như danh sách cấm — trước đây xóa chữ trong ô text thì dự án sau lộ lại đúng khoảng
/// trống là bài học sai quay về y hệt. Xóa hẳn chỉ dành cho mục rác thật sự.
/// </para>
///
/// <para>Use case này áp trạng thái bật/tắt và lời văn người dùng gửi lên cho các mục của MỘT bucket.
/// Tắt cả bucket, chặn một mục, xóa một mục là ba use case riêng cùng thư mục.</para>
/// </summary>
public class SaveLearnedChecklistUseCase
{
    private readonly AppDbContext _db;

    public SaveLearnedChecklistUseCase(AppDbContext db) => _db = db;

    public async Task<SaveLearnedChecklistResult> ExecuteAsync(AgentRoleKey role, string? departmentCode, IReadOnlyList<ChecklistItemInput> inputs, CancellationToken cancellationToken = default)
    {
        var items = await LearnedChecklistBucketLoader.LoadAsync(_db, role, departmentCode, cancellationToken);
        if (items == null)
            return SaveLearnedChecklistResult.AgentNotConfigured;

        var byId = items.ToDictionary(x => x.Id);
        foreach (var input in inputs)
        {
            if (!byId.TryGetValue(input.Id, out var item))
                continue; // mục đã bị xóa ở tab khác — bỏ qua thay vì dựng lại.

            var text = (input.Text ?? string.Empty).Trim();
            if (text.Length > 0 && text != item.Text)
            {
                item.Text = text.Length > 400 ? text[..400] : text;
                item.UpdatedAt = DateTime.UtcNow;
            }

            // Chỉ đổi trạng thái khi tick KHÁC trạng thái đang thấy. Trước đây mọi ô bỏ tick đều thành
            // "người dùng tắt", nên bấm Lưu một lần là biến mọi mục do HỆ THỐNG cất đi (vượt trần, đang chờ,
            // đã gộp) thành danh sách cấm — bài học chưa ai bác bỏ bị chặn vĩnh viễn.
            if (input.Enabled && item.Status != ChecklistItemStatus.Active)
            {
                item.Status = ChecklistItemStatus.Active; // bật tay mục đang chờ/nghỉ/đã gộp.
                item.MergedIntoId = null;
                item.UpdatedAt = DateTime.UtcNow;
            }
            else if (!input.Enabled && item.Status == ChecklistItemStatus.Active)
            {
                item.Status = ChecklistItemStatus.DisabledByUser;
                item.UpdatedAt = DateTime.UtcNow;
            }
        }

        await _db.SaveChangesAsync(cancellationToken);
        return SaveLearnedChecklistResult.Ok;
    }
}
