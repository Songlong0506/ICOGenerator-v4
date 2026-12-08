using ICOGenerator.Domain;
using ICOGenerator.Domain.Enums;

namespace ICOGenerator.Application.SystemLogs;

public record SystemLogListPage(
    IReadOnlyList<SystemLog> Items,
    SystemLogLevel? MinimumLevelFilter,
    string? Search,
    int Page,
    int PageSize,
    int TotalCount,
    // Mức tối thiểu đang ghi vào DB — bộ lọc mức của trang chỉ đưa ra các mức có thể có dòng.
    SystemLogLevel CaptureMinimumLevel)
{
    public int TotalPages => PageSize <= 0 ? 0 : (int)Math.Ceiling(TotalCount / (double)PageSize);

    public bool HasFilter => MinimumLevelFilter != null || !string.IsNullOrWhiteSpace(Search);
}
