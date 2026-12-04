using ICOGenerator.Data;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.DebugInspection;

/// <summary>
/// Debug MCP: danh sách lời gọi model của một dự án (mới nhất trước) — số token, cache, thời gian, lỗi,
/// purpose — KHÔNG kèm request/response (đọc riêng từng lời gọi qua <see cref="GetDebugModelCallQuery"/>).
/// Đây là nguồn chính để tìm chỗ tốn token, chậm hoặc cache kém.
/// </summary>
public class ListDebugModelCallsQuery
{
    private const int MaxTake = 200;
    private readonly AppDbContext _db;

    public ListDebugModelCallsQuery(AppDbContext db) => _db = db;

    public async Task<DebugModelCallPage> ExecuteAsync(
        Guid projectId, string? purpose, bool onlyFailed, Guid? workflowRunId, int skip, int take,
        CancellationToken cancellationToken = default)
    {
        skip = Math.Max(0, skip);
        take = Math.Clamp(take, 1, MaxTake);

        var query = _db.AgentModelCallLogs.AsNoTracking().Where(c => c.ProjectId == projectId);
        if (!string.IsNullOrWhiteSpace(purpose))
            query = query.Where(c => c.Purpose == purpose.Trim());
        if (onlyFailed)
            query = query.Where(c => !c.IsSuccess);
        if (workflowRunId is { } runId)
            query = query.Where(c => c.WorkflowRunId == runId);

        var total = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderByDescending(c => c.CreatedAt)
            .Skip(skip)
            .Take(take)
            .Select(c => new DebugModelCallSummary(
                c.Id, c.CreatedAt, c.AgentName, c.ModelId, c.Purpose, c.Step, c.WorkflowRunId, c.IsSuccess,
                c.HttpStatusCode, c.ErrorMessage, c.PromptTokens, c.CachedPromptTokens, c.CacheWritePromptTokens,
                c.CompletionTokens, c.DurationMs, c.FirstByteMs, c.MaxStreamGapMs))
            .ToListAsync(cancellationToken);

        return new DebugModelCallPage(total, skip, items, skip + items.Count < total ? skip + items.Count : null);
    }
}

public sealed record DebugModelCallPage(int Total, int Skip, IReadOnlyList<DebugModelCallSummary> Calls, int? NextSkip);

public sealed record DebugModelCallSummary(
    Guid Id,
    DateTime CreatedAt,
    string AgentName,
    string ModelId,
    string Purpose,
    int Step,
    Guid? WorkflowRunId,
    bool IsSuccess,
    int? HttpStatusCode,
    string? ErrorMessage,
    int PromptTokens,
    int CachedPromptTokens,
    int CacheWritePromptTokens,
    int CompletionTokens,
    long DurationMs,
    long? FirstByteMs,
    long? MaxStreamGapMs);
