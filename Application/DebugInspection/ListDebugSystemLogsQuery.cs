using ICOGenerator.Data;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Requirements.Sources;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.DebugInspection;

/// <summary>
/// Debug MCP: log Warning/Error đã chép vào bảng <c>SystemLogs</c>, mới nhất trước. Lọc theo dự án bằng
/// cách tìm <c>projectId</c> trong JSON thuộc tính/thông điệp (log không có cột ProjectId riêng — dòng nào
/// không gắn Id dự án thì chỉ thấy khi bỏ lọc dự án).
/// </summary>
public class ListDebugSystemLogsQuery
{
    private const int MaxTake = 200;
    private const int ExceptionChars = 6_000;
    private readonly AppDbContext _db;

    public ListDebugSystemLogsQuery(AppDbContext db) => _db = db;

    public async Task<IReadOnlyList<DebugSystemLog>> ExecuteAsync(
        Guid? projectId, SystemLogLevel minimumLevel, int sinceHours, string? search, int take,
        CancellationToken cancellationToken = default)
    {
        take = Math.Clamp(take, 1, MaxTake);
        var since = DateTime.UtcNow.AddHours(-Math.Clamp(sinceHours <= 0 ? 72 : sinceHours, 1, 24 * 90));
        var levels = Enum.GetValues<SystemLogLevel>().Where(l => l >= minimumLevel).ToList();

        var query = _db.SystemLogs.AsNoTracking().Where(x => x.Timestamp >= since && levels.Contains(x.Level));
        if (projectId is { } id)
        {
            var key = id.ToString();
            query = query.Where(x =>
                (x.Properties != null && x.Properties.Contains(key)) || x.Message.Contains(key));
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x =>
                x.Message.Contains(term) ||
                (x.SourceContext != null && x.SourceContext.Contains(term)) ||
                (x.Exception != null && x.Exception.Contains(term)));
        }

        var rows = await query
            .OrderByDescending(x => x.Timestamp).ThenByDescending(x => x.Id)
            .Take(take)
            .ToListAsync(cancellationToken);

        return rows.Select(x => new DebugSystemLog(
                x.Id, x.Timestamp, x.Level.ToString(), x.SourceContext, x.Message,
                x.Exception == null ? null : DebugTextWindow.Preview(x.Exception, ExceptionChars),
                x.RequestPath, x.Properties))
            .ToList();
    }
}

public sealed record DebugSystemLog(
    long Id, DateTime Timestamp, string Level, string? SourceContext, string Message, string? Exception,
    string? RequestPath, string? Properties);
