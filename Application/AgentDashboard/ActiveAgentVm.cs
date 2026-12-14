namespace ICOGenerator.Application.AgentDashboard;

// One agent that currently has work in flight (its task is Running or Retrying). Drives the
// "đang chạy" indicator on the Manage Agent dashboard.
public record ActiveAgentVm(
    Guid AgentId, string TaskTitle, string TaskType, string Status,
    Guid WorkflowRunId, string? StartedAt, int Attempt);
