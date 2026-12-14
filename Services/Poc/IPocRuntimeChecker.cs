using ICOGenerator.Contracts.Requirements;
using Microsoft.Playwright;
using ICOGenerator.Services.Common;

namespace ICOGenerator.Services.Poc;

public interface IPocRuntimeChecker
{
    /// <param name="uatScenarios">
    /// Bộ kịch bản nghiệm thu sinh TRƯỚC khi dựng POC (xem <see cref="Requirements.UatScenarioService"/>):
    /// runtime lái thật từng bước bằng click để bắt "nút chết"/"thiếu điều khiển" — lớp lỗi mà assertion
    /// do chính agent viết không bao giờ tự tố. Rỗng/null ⇒ bỏ qua lượt lái, hành vi như cũ.
    /// </param>
    Task<PocRuntimeReport> CheckAsync(
        string pocHtmlPath,
        bool captureScreenshots = false,
        IReadOnlyList<UatScenario>? uatScenarios = null,
        CancellationToken cancellationToken = default);
}
