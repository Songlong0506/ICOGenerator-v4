using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Requirements.Chat;

namespace ICOGenerator.Application.Requirements;

/// <summary>
/// SOẠN LẠI câu trả lời cho lượt user cuối (nút "↻ thử lại" trên bong bóng người dùng): xóa câu trả
/// lời cũ rồi chạy lại lượt trên chính câu hỏi đó — câu hỏi KHÔNG đổi, không lượt user nào được ghi
/// thêm. Khác <see cref="RetryBAChatTurnUseCase"/>: đường kia chỉ đóng một lượt đã hỏng và từ chối khi hội thoại
/// đang lành lặn. Xem <see cref="BAChatService.RegenerateLastReplyAsync"/>.
/// </summary>
public class RegenerateBAChatReplyUseCase
{
    private readonly BAChatService _baChatService;

    public RegenerateBAChatReplyUseCase(BAChatService baChatService) => _baChatService = baChatService;

    public Task<BAChatTurnResult> ExecuteAsync(Guid projectId, Action<string>? onStatus = null, Action<string>? onToken = null, CancellationToken cancellationToken = default) =>
        _baChatService.RegenerateLastReplyAsync(projectId, onStatus, onToken, cancellationToken);
}
