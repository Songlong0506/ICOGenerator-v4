using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Requirements.Chat;

namespace ICOGenerator.Application.Requirements;

/// <summary>
/// Cho biết câu trả lời của BA cho lượt hiện tại còn "đang chờ" (lượt hội thoại mới nhất là của người
/// dùng, BA vẫn đang sinh lượt assistant với CancellationToken.None) và liệu lượt chờ đó đã CHẾT hẳn
/// hay chưa. Dùng để khôi phục khung "BA đang soạn…" sau khi tải lại trang giữa chừng — và để không
/// treo ở đó vĩnh viễn khi câu trả lời không bao giờ tới. Xem
/// <see cref="BAChatService.GetReplyStateAsync"/>.
/// </summary>
public class GetBAChatReplyStateQuery
{
    private readonly BAChatService _baChatService;

    public GetBAChatReplyStateQuery(BAChatService baChatService) => _baChatService = baChatService;

    public Task<ChatReplyState> ExecuteAsync(Guid projectId, CancellationToken cancellationToken = default) =>
        _baChatService.GetReplyStateAsync(projectId, cancellationToken);
}
