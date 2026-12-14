using ICOGenerator.Services.Identity;
using Microsoft.Extensions.Logging;

namespace ICOGenerator.Application.UserRoles;

/// <summary>Kết cục của một lời gọi ra IdentityServer từ màn User Roles.</summary>
public enum IdentityServerCallStatus
{
    /// <summary>Gọi xong; <see cref="IdentityServerCallResult{T}.Value"/> có giá trị.</summary>
    Ok,
    /// <summary>Thiếu tham số (role / user rỗng) — chưa gọi IS4.</summary>
    Invalid,
    /// <summary>access_token hết hạn ⇒ trang phải đá người dùng sang ReAuth.</summary>
    SessionExpired,
    /// <summary>IS4 lỗi hoặc không với tới — đã ghi log, trang chỉ báo lỗi.</summary>
    Failed
}

public sealed record IdentityServerCallResult<T>(IdentityServerCallStatus Status, T? Value = default)
{
    public static IdentityServerCallResult<T> Ok(T value) => new(IdentityServerCallStatus.Ok, value);
    public static IdentityServerCallResult<T> Invalid() => new(IdentityServerCallStatus.Invalid);
}

/// <summary>
/// Bọc một lời gọi IS4 theo đúng một kiểu cho mọi thao tác của màn User Roles: phiên hết hạn ⇒
/// <see cref="IdentityServerCallStatus.SessionExpired"/>, lỗi khác ⇒ ghi log rồi
/// <see cref="IdentityServerCallStatus.Failed"/>. Không ném ra ngoài, để IS4 lỗi/không với tới (hoặc chạy
/// ở chế độ đăng nhập cục bộ không có access_token) không làm sập trang.
/// </summary>
internal static class IdentityServerCall
{
    public static async Task<IdentityServerCallResult<T>> RunAsync<T>(
        Func<Task<T>> call, ILogger logger, Action<ILogger, Exception> logFailure)
    {
        try
        {
            return IdentityServerCallResult<T>.Ok(await call());
        }
        catch (IdentityServerSessionExpiredException)
        {
            return new(IdentityServerCallStatus.SessionExpired);
        }
        catch (Exception ex)
        {
            logFailure(logger, ex);
            return new(IdentityServerCallStatus.Failed);
        }
    }
}
