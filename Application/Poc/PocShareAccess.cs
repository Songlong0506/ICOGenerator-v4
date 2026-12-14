using ICOGenerator.Domain;

namespace ICOGenerator.Application.Poc;

/// <summary>
/// Thứ một token hợp lệ mở ra: project được xem + người nhận link (<see cref="PocShareLink.Label"/>).
/// <paramref name="RecipientName"/> rỗng chỉ với link tạo từ trước khi "Send to" thành bắt buộc — khi đó
/// khách vẫn phải tự gõ tên lúc góp ý. <paramref name="LinkId"/> là danh tính của khách: ghi chú ghi qua
/// link mang id này, và trang khách chỉ thấy/xoá/gửi ghi chú của đúng nó (<see cref="PocComment.PocShareLinkId"/>).
/// </summary>
public record PocShareAccess(Guid ProjectId, string? RecipientName, Guid LinkId);
