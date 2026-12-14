using ICOGenerator.Application.Workflows;

namespace ICOGenerator.Application.AgentDashboard;

// The live operation feed for one agent's in-flight (or most recent) task. Powers the debug popup:
// the progress events are the actual steps the agent is taking (thinking / tool / observation / …).
public record AgentActivityVm(
    bool HasActivity, bool IsRunning,
    Guid AgentId, string? AgentName,
    string? TaskTitle, string? TaskType, string? TaskStatus,
    Guid? WorkflowRunId, string? StartedAt, string? FinishedAt, int Attempt, string? Error,
    IReadOnlyList<WorkflowProgressEventVm> Events, long LastEventSeq);
