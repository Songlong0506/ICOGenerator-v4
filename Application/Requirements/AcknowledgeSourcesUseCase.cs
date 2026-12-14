using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Requirements.Chat;

namespace ICOGenerator.Application.Requirements;

/// <summary>
/// Sau upload tài liệu nguồn: lưu lượt user (ghi chú + file đính kèm để bubble hiển thị ảnh trong
/// hội thoại) rồi BA tóm tắt những gì đọc được + xin xác nhận (thêm một lượt assistant; lỗi LLM được
/// lưu thành lượt ⚠️ có nút "Thử lại"). <paramref name="note"/> là ghi chú tùy chọn người dùng gõ
/// cạnh ảnh trong khung chat trước khi gửi; <paramref name="attachments"/> là các file vừa upload.
/// Fail-open — trả false khi bước tóm tắt không thành công.
/// </summary>
public class AcknowledgeSourcesUseCase
{
    private readonly BAChatService _baChatService;

    public AcknowledgeSourcesUseCase(BAChatService baChatService) => _baChatService = baChatService;

    public Task<bool> ExecuteAsync(Guid projectId, string? note = null, IReadOnlyList<ChatAttachment>? attachments = null, CancellationToken cancellationToken = default) =>
        _baChatService.AcknowledgeSourcesAsync(projectId, note, attachments, cancellationToken);
}
