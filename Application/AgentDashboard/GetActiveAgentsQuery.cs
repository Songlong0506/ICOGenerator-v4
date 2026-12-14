using ICOGenerator.Data;
using ICOGenerator.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.AgentDashboard;

/// <summary>Các agent đang có task chạy (Running/Retrying) của một project — đèn "đang chạy" trên dashboard.</summary>
public class GetActiveAgentsQuery
{
    private readonly AppDbContext _db;

    public GetActiveAgentsQuery(AppDbContext db) => _db = db;

    public async Task<IReadOnlyList<ActiveAgentVm>> ExecuteAsync(Guid projectId)
    {
        return await _db.AgentTasks
            .AsNoTracking()
            .Where(x => x.ProjectId == projectId
                        && x.AgentId != null
                        && (x.Status == AgentTaskStatus.Running || x.Status == AgentTaskStatus.Retrying))
            .OrderByDescending(x => x.StartedAt)
            .Select(x => new ActiveAgentVm(
                x.AgentId!.Value,
                x.Title,
                x.Type.ToString(),
                x.Status.ToString(),
                x.WorkflowRunId,
                x.StartedAt != null ? x.StartedAt.Value.ToString("o") : null,
                x.Attempt))
            .ToListAsync();
    }
}
