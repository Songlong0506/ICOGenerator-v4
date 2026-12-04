using ICOGenerator.Data;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.DebugInspection;

/// <summary>
/// Debug MCP: các task pipeline của một dự án (theo thứ tự tạo) — loại, trạng thái, số lần thử, thời gian,
/// lỗi rút gọn, có phải vòng chỉnh sửa không. Nội dung Input/Output đầy đủ đọc qua <see cref="GetDebugAgentTaskQuery"/>.
/// </summary>
public class ListDebugAgentTasksQuery
{
    private const int PreviewChars = 300;
    private readonly AppDbContext _db;

    public ListDebugAgentTasksQuery(AppDbContext db) => _db = db;

    public async Task<IReadOnlyList<DebugAgentTaskSummary>> ExecuteAsync(
        Guid projectId, Guid? workflowRunId, CancellationToken cancellationToken = default)
    {
        var query = _db.AgentTasks.AsNoTracking().Where(t => t.ProjectId == projectId);
        if (workflowRunId is { } runId)
            query = query.Where(t => t.WorkflowRunId == runId);

        var rows = await query
            .OrderBy(t => t.CreatedAt)
            .Select(t => new
            {
                t.Id, t.WorkflowRunId, t.Type, t.Status, t.Title, t.Attempt, t.CreatedAt, t.StartedAt, t.FinishedAt,
                t.Error, IsRevision = t.RevisionFeedback != null,
                InputChars = t.Input.Length, OutputChars = t.Output == null ? 0 : t.Output.Length,
            })
            .ToListAsync(cancellationToken);

        return rows.Select(t => new DebugAgentTaskSummary(
                t.Id, t.WorkflowRunId, t.Type.ToString(), t.Status.ToString(), t.Title, t.Attempt, t.IsRevision,
                t.CreatedAt, t.StartedAt, t.FinishedAt,
                t.StartedAt != null && t.FinishedAt != null ? (long)(t.FinishedAt.Value - t.StartedAt.Value).TotalSeconds : null,
                t.InputChars, t.OutputChars,
                t.Error == null ? null : DebugTextWindow.Preview(t.Error, PreviewChars)))
            .ToList();
    }
}

public sealed record DebugAgentTaskSummary(
    Guid Id,
    Guid WorkflowRunId,
    string Type,
    string Status,
    string Title,
    int Attempt,
    bool IsRevision,
    DateTime CreatedAt,
    DateTime? StartedAt,
    DateTime? FinishedAt,
    long? DurationSeconds,
    int InputChars,
    int OutputChars,
    string? Error);
