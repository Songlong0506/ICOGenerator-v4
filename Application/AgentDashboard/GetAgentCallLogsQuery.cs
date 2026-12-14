using ICOGenerator.Data;
using ICOGenerator.Domain;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.AgentDashboard;

// One row in an agent's AI call-log list (serialized to camelCase JSON for the Manage Agent popup).
public record AgentCallLogListItem(
    Guid Id, string AgentName, string ModelId, string Purpose,
    int Step, int PromptTokens, int CachedPromptTokens, int CacheWritePromptTokens, int CompletionTokens, int TotalTokens, long DurationMs,
    long? FirstByteMs, long? MaxStreamGapMs, int? HttpStatusCode, bool IsSuccess, string? ErrorMessage, DateTime CreatedAt);

// A single page of an agent's AI call logs (mirrors ProjectListPage so the popup pager
// can share the same paging metadata/style as the Projects table).
// Purposes: distinct purpose values across the agent's logs (unfiltered) — feeds the popup's
// Purpose filter dropdown so it stays complete no matter which filters are currently applied.
public record AgentCallLogPage(
    IReadOnlyList<AgentCallLogListItem> Items,
    int Page,
    int PageSize,
    int TotalCount,
    IReadOnlyList<string> Purposes)
{
    public int TotalPages => PageSize <= 0 ? 0 : (int)Math.Ceiling(TotalCount / (double)PageSize);

    // Hai cờ này đi ra JSON dạng camelCase và được agent-dashboard.js đọc để bật/tắt chevron ‹ › của
    // pager — không phải trang phân trang phía server nào cũng cần (các trang render bằng partial
    // _Pager chỉ đọc TotalPages), nên đừng chép chúng sang page model khác khi chưa có ai dùng.
    public bool HasPrevious => Page > 1;
    public bool HasNext => Page < TotalPages;
}

public class GetAgentCallLogsQuery
{
    public const int DefaultPageSize = 15;

    private readonly AppDbContext _db;

    public GetAgentCallLogsQuery(AppDbContext db)
    {
        _db = db;
    }

    // Filters (all optional) map to the popup's filter bar: Time (from/to), Purpose and Status.
    // Times arrive as UTC wall-clock (CreatedAt is stored in UTC), so they compare directly
    // against the column.
    //
    // Sắp xếp: bảng phân trang ở server nên sort cũng phải ở server — sort trong JS chỉ xếp lại 10 dòng
    // của trang đang xem. `sort` nhận "tokens" | "duration" (bấm tiêu đề cột ở popup), giá trị khác hoặc
    // rỗng ⇒ mặc định mới nhất trước. `dir` = "asc" | "desc" (mặc định desc). Hai dòng bằng nhau thì
    // xếp mới nhất trước, rồi theo Id để thứ tự ổn định giữa các trang.
    public async Task<AgentCallLogPage> ExecuteAsync(
        Guid projectId, Guid agentId, int page = 1, int pageSize = DefaultPageSize,
        string? purpose = null, string? status = null,
        DateTime? fromUtc = null, DateTime? toUtc = null,
        string? sort = null, string? dir = null)
    {
        if (page < 1) page = 1;
        if (pageSize < 1) pageSize = DefaultPageSize;

        var scope = _db.AgentModelCallLogs
            .AsNoTracking()
            .Where(x => x.ProjectId == projectId && x.AgentId == agentId);

        // Distinct purposes across all of this agent's logs (before filters) for the dropdown.
        var purposes = await scope
            .Where(x => x.Purpose != "")
            .Select(x => x.Purpose)
            .Distinct()
            .OrderBy(p => p)
            .ToListAsync();

        var filtered = scope;

        if (!string.IsNullOrWhiteSpace(purpose))
            filtered = filtered.Where(x => x.Purpose == purpose);

        if (string.Equals(status, "success", StringComparison.OrdinalIgnoreCase))
            filtered = filtered.Where(x => x.IsSuccess);
        else if (string.Equals(status, "error", StringComparison.OrdinalIgnoreCase))
            filtered = filtered.Where(x => !x.IsSuccess);


        if (fromUtc.HasValue)
        {
            var from = DateTime.SpecifyKind(fromUtc.Value, DateTimeKind.Unspecified);
            filtered = filtered.Where(x => x.CreatedAt >= from);
        }
        if (toUtc.HasValue)
        {
            var to = DateTime.SpecifyKind(toUtc.Value, DateTimeKind.Unspecified);
            filtered = filtered.Where(x => x.CreatedAt <= to);
        }

        var baseQuery = ApplySort(filtered, sort, dir);

        var totalCount = await baseQuery.CountAsync();

        var items = await baseQuery
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new AgentCallLogListItem(
                x.Id,
                x.AgentName,
                x.ModelId,
                x.Purpose,
                x.Step,
                x.PromptTokens,
                x.CachedPromptTokens,
                x.CacheWritePromptTokens,
                x.CompletionTokens,
                x.TotalTokens,
                x.DurationMs,
                x.FirstByteMs,
                x.MaxStreamGapMs,
                x.HttpStatusCode,
                x.IsSuccess,
                x.ErrorMessage,
                x.CreatedAt))
            .ToListAsync();

        return new AgentCallLogPage(items, page, pageSize, totalCount, purposes);
    }

    private static IOrderedQueryable<AgentModelCallLog> ApplySort(
        IQueryable<AgentModelCallLog> query, string? sort, string? dir)
    {
        var asc = string.Equals(dir, "asc", StringComparison.OrdinalIgnoreCase);

        IOrderedQueryable<AgentModelCallLog>? ordered = sort?.ToLowerInvariant() switch
        {
            "tokens" => asc ? query.OrderBy(x => x.TotalTokens) : query.OrderByDescending(x => x.TotalTokens),
            "duration" => asc ? query.OrderBy(x => x.DurationMs) : query.OrderByDescending(x => x.DurationMs),
            _ => null
        };

        return ordered is null
            ? query.OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id)
            : ordered.ThenByDescending(x => x.CreatedAt).ThenBy(x => x.Id);
    }
}
