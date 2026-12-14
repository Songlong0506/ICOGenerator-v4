using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Requirements.Chat;

namespace ICOGenerator.Application.Requirements;

/// <summary>
/// Sửa lượt user vừa gửi rồi trả lời lại: ghi đè nội dung lượt user mới nhất, xóa câu trả lời cũ và
/// chạy lại lượt. Các con trỏ gộp (bản đồ bao phủ, nhật ký chốt, bộ nhớ) được kéo lùi để mọi bản đúc
/// kết dựng lại từ nội dung ĐÃ SỬA — xem <see cref="BAChatService.EditLastUserTurnAsync"/>.
/// </summary>
public class EditLastBAChatMessageUseCase
{
    private readonly BAChatService _baChatService;

    public EditLastBAChatMessageUseCase(BAChatService baChatService) => _baChatService = baChatService;

    public Task<BAChatTurnResult> ExecuteAsync(Guid projectId, string message,
        Action<string>? onStatus = null, Action<string>? onToken = null, CancellationToken cancellationToken = default) =>
        _baChatService.EditLastUserTurnAsync(projectId, message, onStatus, onToken, cancellationToken);
}
