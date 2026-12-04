using ICOGenerator.Data;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.DebugInspection;

/// <summary>Debug MCP: một phần (input / output / error / revisionFeedback) của một task pipeline, theo cửa sổ ký tự.</summary>
public class GetDebugAgentTaskQuery
{
    public static readonly IReadOnlyList<string> Parts = ["input", "output", "error", "revisionFeedback"];

    private readonly AppDbContext _db;

    public GetDebugAgentTaskQuery(AppDbContext db) => _db = db;

    /// <returns>null khi không có task hoặc <paramref name="part"/> lạ.</returns>
    public async Task<DebugAgentTaskPart?> ExecuteAsync(
        Guid taskId, string? part, int offset, int maxChars, CancellationToken cancellationToken = default)
    {
        var name = Parts.FirstOrDefault(p => string.Equals(p, part?.Trim() ?? "output", StringComparison.OrdinalIgnoreCase));
        if (name == null)
            return null;

        var task = await _db.AgentTasks.AsNoTracking().FirstOrDefaultAsync(t => t.Id == taskId, cancellationToken);
        if (task == null)
            return null;

        var text = name switch
        {
            "input" => task.Input,
            "error" => task.Error,
            "revisionFeedback" => task.RevisionFeedback,
            _ => task.Output,
        };

        return new DebugAgentTaskPart(
            task.Id, task.ProjectId, task.WorkflowRunId, task.Type.ToString(), task.Status.ToString(), task.Title,
            name, DebugTextWindow.Create(text, offset, maxChars));
    }
}

public sealed record DebugAgentTaskPart(
    Guid Id, Guid ProjectId, Guid WorkflowRunId, string Type, string Status, string Title, string Part, DebugTextWindow Content);
