using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Requirements.Chat;

namespace ICOGenerator.Application.Requirements;

/// <summary>
/// Thử lại lượt BA vừa lỗi LLM: xóa lượt lỗi cuối rồi chạy lại lượt chat trên transcript hiện có
/// (không ghi thêm lượt user). Trả <see cref="ChatWithBAResult.NothingToRetry"/> khi lượt cuối
/// không phải thông báo lỗi.
/// </summary>
public class RetryBAChatTurnUseCase
{
    private readonly BAChatService _baChatService;

    public RetryBAChatTurnUseCase(BAChatService baChatService) => _baChatService = baChatService;

    public Task<BAChatTurnResult> ExecuteAsync(Guid projectId, Action<string>? onStatus = null, Action<string>? onToken = null, CancellationToken cancellationToken = default) =>
        _baChatService.RetryLastTurnAsync(projectId, onStatus, onToken, cancellationToken);
}
