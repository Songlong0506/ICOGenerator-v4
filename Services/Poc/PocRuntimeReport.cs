namespace ICOGenerator.Services.Poc;

/// <summary>Ảnh chụp một màn hình POC (PNG) để tầng Visual QA (vision model) chấm bố cục/dữ liệu mẫu.</summary>
public sealed record PocScreenshot(string Screen, byte[] Png);

/// <summary>
/// Kết quả LÁI THẬT một kịch bản nghiệm thu (UAT) trên POC: đi từng bước, tìm đúng nút/điều khiển được
/// nhắc tới rồi CLICK và xem màn hình có đổi gì không. Khác <c>window.pocScenarios()</c> (agent tự viết,
/// tự chấm bằng cách gọi hàm nội bộ), lớp này chạm vào đúng thứ người dùng sẽ chạm.
/// </summary>
public sealed record PocUatDriveResult(string Title, bool Pass, string Detail)
{
    /// <summary>Không gãy, nhưng máy chỉ chấm được phần đầu — xem <see cref="PocCheckLine.IsPartial"/>.</summary>
    public bool Partial => Pass && PocCheckLine.AdmitsPartial(Detail);
}

/// <summary>Một bảng dữ liệu đọc được từ màn hình POC — nguyên liệu cho <see cref="PocCrossScreenConsistency"/>.</summary>
public sealed record PocScreenTable(string Screen, IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string>> Rows);

/// <summary>Kết quả một lần kiểm tra runtime POC. <see cref="Ran"/> = false nghĩa là bị bỏ qua (không có browser/tắt cấu hình) — audit vẫn tiếp tục với phần tĩnh.</summary>
public sealed record PocRuntimeReport(
    bool Ran,
    string? SkipReason,
    IReadOnlyList<string> Issues,
    IReadOnlyList<string> SelfTestResults,
    IReadOnlyList<PocScreenshot> Screenshots,
    IReadOnlyList<string> ScenarioResults,
    IReadOnlyList<PocUatDriveResult> UatDriveResults,
    IReadOnlyList<PocScreenTable> ScreenTables)
{
    public static PocRuntimeReport Skipped(string reason) =>
        new(false, reason, Array.Empty<string>(), Array.Empty<string>(), Array.Empty<PocScreenshot>(),
            Array.Empty<string>(),
            Array.Empty<PocUatDriveResult>(), Array.Empty<PocScreenTable>());
}
