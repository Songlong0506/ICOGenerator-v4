using ICOGenerator.Contracts.Requirements;

namespace ICOGenerator.Services.Poc;

/// <summary>Kết quả mở thử ứng dụng: số trang đã đi qua và các lỗi nhìn thấy (rỗng = sạch).</summary>
public sealed record GeneratedAppPageReport(int PagesOpened, IReadOnlyList<string> Issues);

/// <summary>
/// Phần TRÌNH DUYỆT của cổng chạy thử ứng dụng thật (<c>GeneratedAppRuntimeVerifier</c>) — cùng Chromium và cùng bộ
/// lái kịch bản với tầng tự kiểm POC, nhưng mở một địa chỉ http thay vì file demo. Trả null khi máy không có trình
/// duyệt: không đo được thì không kết luận.
/// </summary>
public interface IGeneratedAppBrowser
{
    /// <summary>Mở trang đầu rồi từng liên kết menu, gom lỗi JS, lỗi 5xx và file giao diện 404.</summary>
    Task<GeneratedAppPageReport?> OpenAppAsync(string baseUrl, CancellationToken cancellationToken);

    /// <summary>Lái một kịch bản nghiệm thu trên ứng dụng đang chạy ở <paramref name="baseUrl"/>.</summary>
    Task<PocUatDriveResult?> DriveAppScenarioAsync(string baseUrl, UatScenario scenario, int index, CancellationToken cancellationToken);
}
