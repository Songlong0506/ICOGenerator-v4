using System.Security.Claims;
using ICOGenerator.Application.Poc;
using ICOGenerator.Localization;
using ICOGenerator.Services.Security;

namespace ICOGenerator.Application.Requirements;

/// <summary>Vì sao một lần ghi vào hội thoại BA bị từ chối.</summary>
public enum ChatWriteDenial
{
    None,

    /// <summary>Người gọi không phải chủ project — người xem chéo (ProjectsViewAll) chỉ được ĐỌC hội thoại.</summary>
    NotOwner,

    /// <summary>Bản demo đã "Approve POC" — xem <see cref="PocAcceptanceGate"/>.</summary>
    Locked
}

/// <summary>
/// CHỐT GHI VÀO HỘI THOẠI BA — hai luật cho đúng các cửa ghi vào transcript của màn Requirements (gửi/thử lại/
/// sửa/soạn lại lượt chat, 📎 tải tài liệu, ghi chú trên Brief, đổi dạng màn, mở hội thoại mới):
/// <list type="number">
/// <item>CHỈ CHỦ PROJECT ghi được. <c>[RequireProjectAccess]</c> cho người có ProjectsViewAll (Admin/TeamDev…)
/// vào trang của project bất kỳ — họ vẫn XEM được hội thoại, nhưng dù được gán đủ mọi quyền cũng không chat thay chủ.</item>
/// <item>KHOÁ SAU NGHIỆM THU (<see cref="PocAcceptanceGate"/>).</item>
/// </list>
/// Thứ tự kiểm giữ nguyên: chủ project trước, khoá sau. Trước đây hai luật này là năm cặp <c>if</c> chép lại
/// trong <c>RequirementsController</c>; gom về đây để một cửa ghi mới không quên một trong hai.
/// Mỗi cửa vẫn tự chọn cách trả lời (403/409 trước khi mở SSE, TempData, JSON) qua <see cref="MessageFor"/>.
/// </summary>
public class RequirementChatWriteGate
{
    private readonly IProjectAccessGuard _projectAccessGuard;
    private readonly PocAcceptanceGate _acceptanceGate;

    public RequirementChatWriteGate(IProjectAccessGuard projectAccessGuard, PocAcceptanceGate acceptanceGate)
    {
        _projectAccessGuard = projectAccessGuard;
        _acceptanceGate = acceptanceGate;
    }

    /// <summary>Người gọi có phải chủ project không — màn Requirements dùng để bật/tắt ô chat.</summary>
    public Task<bool> IsOwnerAsync(ClaimsPrincipal user, Guid projectId, CancellationToken cancellationToken = default) =>
        _projectAccessGuard.IsProjectOwnerAsync(user, projectId, cancellationToken);

    public async Task<ChatWriteDenial> CheckAsync(ClaimsPrincipal user, Guid projectId, CancellationToken cancellationToken = default)
    {
        if (!await IsOwnerAsync(user, projectId, cancellationToken))
            return ChatWriteDenial.NotOwner;
        if (await _acceptanceGate.IsLockedAsync(projectId, cancellationToken))
            return ChatWriteDenial.Locked;
        return ChatWriteDenial.None;
    }

    /// <summary>Câu giải thích cho người dùng của một lần từ chối.</summary>
    public static string MessageFor(ChatWriteDenial denial) => denial switch
    {
        ChatWriteDenial.NotOwner => Loc.T("RequirementsController.ChatOwnerOnly"),
        ChatWriteDenial.Locked => PocAcceptanceGate.LockedMessage,
        _ => string.Empty
    };
}
