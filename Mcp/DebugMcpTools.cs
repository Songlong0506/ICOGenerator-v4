using System.ComponentModel;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using ICOGenerator.Application.DebugInspection;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Requirements.Coverage;
using ModelContextProtocol.Server;

namespace ICOGenerator.Mcp;

/// <summary>
/// Các tool của endpoint MCP debug (<c>/mcp/debug</c>) — lớp mỏng như controller: đọc tham số, gọi một query ở
/// <c>Application/DebugInspection</c>, trả JSON. TẤT CẢ đều chỉ đọc. Mô tả tool viết bằng tiếng Anh vì người đọc
/// là model của client MCP, không phải người dùng app. Bối cảnh + cách nối Claude Code: docs/operations.md.
/// </summary>
[McpServerToolType]
public sealed class DebugMcpTools
{
    private static readonly JsonSerializerOptions Json = new()
    {
        // Giữ nguyên chữ tiếng Việt (không \uXXXX): đọc được và tốn ít token hơn hẳn.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly IServiceProvider _services;
    private readonly ILogger<DebugMcpTools> _logger;

    public DebugMcpTools(IServiceProvider services, ILogger<DebugMcpTools> logger)
    {
        _services = services;
        _logger = logger;
    }

    [McpServerTool(Name = "list_projects", ReadOnly = true, Idempotent = true)]
    [Description("Lists ICOGenerator projects, newest first, optionally filtered by a substring of the name/description. Use it to find a projectId.")]
    public async Task<string> ListProjects(
        [Description("Optional substring of the project name or description.")] string? search = null,
        [Description("Max rows (1-100).")] int take = 30,
        CancellationToken cancellationToken = default)
    {
        Trace(nameof(ListProjects), search);
        return Serialize(await Get<ListDebugProjectsQuery>().ExecuteAsync(search, take, cancellationToken));
    }

    [McpServerTool(Name = "get_project_overview", ReadOnly = true, Idempotent = true)]
    [Description("One-call summary of a project: documents (ids, versions, sizes, revision counts), workflow runs, agent task status counts, model-call statistics per purpose (calls, failures, tokens, cache, latency), conversation counters, POC comment counts and the size of each internal state field. Start here, then drill down with the other tools.")]
    public async Task<string> GetProjectOverview(
        [Description("Project id (GUID).")] string projectId,
        CancellationToken cancellationToken = default)
    {
        Trace(nameof(GetProjectOverview), projectId);
        if (!TryParse(projectId, out var id)) return BadId(nameof(projectId));
        var result = await Get<GetDebugProjectOverviewQuery>().ExecuteAsync(id, cancellationToken);
        return result == null ? NotFound("project") : Serialize(result);
    }

    [McpServerTool(Name = "get_project_state", ReadOnly = true, Idempotent = true)]
    [Description("Reads one internal state field of a project (the memory the BA agent and pipeline rely on). Allowed fields: ConversationSummary, RequirementCoverageMap, OpenQuestions, CoverageUndoSnapshot, PermissionMatrix, FlowMap, UxBlueprint, ReportMap, PendingChecklistHarvestVersion. Paged by characters: call again with offset = nextOffset.")]
    public async Task<string> GetProjectState(
        [Description("Project id (GUID).")] string projectId,
        [Description("Field name, e.g. RequirementCoverageMap.")] string field,
        [Description("Character offset to start from.")] int offset = 0,
        [Description("Max characters to return (default 20000, max 100000).")] int maxChars = DebugTextWindow.DefaultMaxChars,
        CancellationToken cancellationToken = default)
    {
        Trace(nameof(GetProjectState), $"{projectId} {field}");
        if (!TryParse(projectId, out var id)) return BadId(nameof(projectId));
        var result = await Get<GetDebugProjectStateQuery>().ExecuteAsync(id, field, offset, maxChars, cancellationToken);
        return result == null ? NotFound("project or field") : Serialize(result);
    }

    [McpServerTool(Name = "get_conversation", ReadOnly = true, Idempotent = true)]
    [Description("The chat between users and agents (mainly the Business Analyst) of a project, oldest first, decrypted. Each message is truncated to maxCharsPerMessage; side payloads (suggestions, questions, column/flow maps, attachments) are previewed. Page with skip/take.")]
    public async Task<string> GetConversation(
        [Description("Project id (GUID).")] string projectId,
        [Description("Messages to skip from the start.")] int skip = 0,
        [Description("Messages to return (1-200).")] int take = 50,
        [Description("Include archived (reset) messages.")] bool includeArchived = false,
        [Description("Max characters per message (default 4000).")] int maxCharsPerMessage = 4_000,
        CancellationToken cancellationToken = default)
    {
        Trace(nameof(GetConversation), projectId);
        if (!TryParse(projectId, out var id)) return BadId(nameof(projectId));
        return Serialize(await Get<GetDebugConversationQuery>()
            .ExecuteAsync(id, skip, take, includeArchived, maxCharsPerMessage, cancellationToken));
    }

    [McpServerTool(Name = "get_document", ReadOnly = true, Idempotent = true)]
    [Description("Content of a project document (Product Brief, BRD/SRS/FSD, user stories, AI Design Spec, architecture…) as stored in the database, either current or a past revision, plus its revision list. Document ids come from get_project_overview. Paged by characters.")]
    public async Task<string> GetDocument(
        [Description("Document id (GUID).")] string documentId,
        [Description("Revision number; omit for the current content.")] int? revision = null,
        [Description("Character offset to start from.")] int offset = 0,
        [Description("Max characters to return (default 20000, max 100000).")] int maxChars = DebugTextWindow.DefaultMaxChars,
        CancellationToken cancellationToken = default)
    {
        Trace(nameof(GetDocument), $"{documentId} rev={revision}");
        if (!TryParse(documentId, out var id)) return BadId(nameof(documentId));
        var result = await Get<GetDebugDocumentQuery>().ExecuteAsync(id, revision, offset, maxChars, cancellationToken);
        return result == null ? NotFound("document or revision") : Serialize(result);
    }

    [McpServerTool(Name = "list_workspace_files", ReadOnly = true, Idempotent = true)]
    [Description("Lists files on the server disk for a project (recursive, max 1000). area='workspace' (default) is the project folder: 01_Requirement, 02_Design, 03_Architecture, 04_Implementation (poc-demo.html, poc-history/, src/), 05_Test. area='poc-variants' holds model-trial POC variants. .git, node_modules, bin, obj and likely secret files are hidden.")]
    public async Task<string> ListWorkspaceFiles(
        [Description("Project id (GUID).")] string projectId,
        [Description("Sub-folder relative to the area root, e.g. 04_Implementation. Omit for the root.")] string? path = null,
        [Description("'workspace' (default) or 'poc-variants'.")] string? area = null,
        CancellationToken cancellationToken = default)
    {
        Trace(nameof(ListWorkspaceFiles), $"{projectId} {area} {path}");
        if (!TryParse(projectId, out var id)) return BadId(nameof(projectId));
        try
        {
            var result = await Get<ListDebugWorkspaceFilesQuery>().ExecuteAsync(id, area, path, cancellationToken);
            return result == null ? NotFound("project or area") : Serialize(result);
        }
        catch (InvalidOperationException ex)
        {
            return Error(ex.Message);
        }
    }

    [McpServerTool(Name = "read_workspace_file", ReadOnly = true, Idempotent = true)]
    [Description("Reads a text file from the project's folder on the server disk (e.g. 04_Implementation/poc-demo.html, a Product Brief markdown, code under src/). Path is relative, as returned by list_workspace_files. Paged by characters: call again with offset = nextOffset. Binary files return only their size.")]
    public async Task<string> ReadWorkspaceFile(
        [Description("Project id (GUID).")] string projectId,
        [Description("File path relative to the area root.")] string path,
        [Description("Character offset to start from.")] int offset = 0,
        [Description("Max characters to return (default 20000, max 100000).")] int maxChars = DebugTextWindow.DefaultMaxChars,
        [Description("'workspace' (default) or 'poc-variants'.")] string? area = null,
        CancellationToken cancellationToken = default)
    {
        Trace(nameof(ReadWorkspaceFile), $"{projectId} {area} {path}");
        if (!TryParse(projectId, out var id)) return BadId(nameof(projectId));
        return Serialize(await Get<ReadDebugWorkspaceFileQuery>().ExecuteAsync(id, area, path, offset, maxChars, cancellationToken));
    }

    [McpServerTool(Name = "list_model_calls", ReadOnly = true, Idempotent = true)]
    [Description("LLM calls made for a project, newest first, without request/response bodies: agent, model, purpose, step, success, HTTP status, error, prompt/cached/cache-write/completion tokens, duration, time to first byte, max stream gap. Use it to find expensive, slow, failing or poorly cached calls.")]
    public async Task<string> ListModelCalls(
        [Description("Project id (GUID).")] string projectId,
        [Description("Exact purpose to filter on (see get_project_overview).")] string? purpose = null,
        [Description("Only failed calls.")] bool onlyFailed = false,
        [Description("Only calls of this workflow run (GUID).")] string? workflowRunId = null,
        [Description("Rows to skip.")] int skip = 0,
        [Description("Rows to return (1-200).")] int take = 50,
        CancellationToken cancellationToken = default)
    {
        Trace(nameof(ListModelCalls), $"{projectId} {purpose}");
        if (!TryParse(projectId, out var id)) return BadId(nameof(projectId));
        Guid? runId = null;
        if (!string.IsNullOrWhiteSpace(workflowRunId))
        {
            if (!TryParse(workflowRunId, out var parsed)) return BadId(nameof(workflowRunId));
            runId = parsed;
        }
        return Serialize(await Get<ListDebugModelCallsQuery>()
            .ExecuteAsync(id, purpose, onlyFailed, runId, skip, take, cancellationToken));
    }

    [McpServerTool(Name = "get_model_call", ReadOnly = true, Idempotent = true)]
    [Description("The request JSON (system prompt, history, tools) or the response text of one LLM call, decrypted, paged by characters.")]
    public async Task<string> GetModelCall(
        [Description("Model call id (GUID) from list_model_calls.")] string callId,
        [Description("'request' (default) or 'response'.")] string? part = null,
        [Description("Character offset to start from.")] int offset = 0,
        [Description("Max characters to return (default 20000, max 100000).")] int maxChars = DebugTextWindow.DefaultMaxChars,
        CancellationToken cancellationToken = default)
    {
        Trace(nameof(GetModelCall), $"{callId} {part}");
        if (!TryParse(callId, out var id)) return BadId(nameof(callId));
        var result = await Get<GetDebugModelCallQuery>().ExecuteAsync(id, part, offset, maxChars, cancellationToken);
        return result == null ? NotFound("model call") : Serialize(result);
    }

    [McpServerTool(Name = "list_agent_tasks", ReadOnly = true, Idempotent = true)]
    [Description("Delivery-pipeline tasks of a project in creation order: type, status, attempt, revision flag, timings, input/output sizes and a short error preview.")]
    public async Task<string> ListAgentTasks(
        [Description("Project id (GUID).")] string projectId,
        [Description("Only tasks of this workflow run (GUID).")] string? workflowRunId = null,
        CancellationToken cancellationToken = default)
    {
        Trace(nameof(ListAgentTasks), projectId);
        if (!TryParse(projectId, out var id)) return BadId(nameof(projectId));
        Guid? runId = null;
        if (!string.IsNullOrWhiteSpace(workflowRunId))
        {
            if (!TryParse(workflowRunId, out var parsed)) return BadId(nameof(workflowRunId));
            runId = parsed;
        }
        return Serialize(await Get<ListDebugAgentTasksQuery>().ExecuteAsync(id, runId, cancellationToken));
    }

    [McpServerTool(Name = "get_agent_task", ReadOnly = true, Idempotent = true)]
    [Description("One part of a pipeline task: 'input', 'output' (default), 'error' or 'revisionFeedback', paged by characters.")]
    public async Task<string> GetAgentTask(
        [Description("Task id (GUID) from list_agent_tasks.")] string taskId,
        [Description("'input', 'output', 'error' or 'revisionFeedback'.")] string? part = null,
        [Description("Character offset to start from.")] int offset = 0,
        [Description("Max characters to return (default 20000, max 100000).")] int maxChars = DebugTextWindow.DefaultMaxChars,
        CancellationToken cancellationToken = default)
    {
        Trace(nameof(GetAgentTask), $"{taskId} {part}");
        if (!TryParse(taskId, out var id)) return BadId(nameof(taskId));
        var result = await Get<GetDebugAgentTaskQuery>().ExecuteAsync(id, part, offset, maxChars, cancellationToken);
        return result == null ? NotFound("task or part") : Serialize(result);
    }

    [McpServerTool(Name = "list_review_comments", ReadOnly = true, Idempotent = true)]
    [Description("All reviewer comments of a project (pinned on the POC or on the Product Brief preview), including withdrawn ones, with status, route and the developer's handover note.")]
    public async Task<string> ListReviewComments(
        [Description("Project id (GUID).")] string projectId,
        CancellationToken cancellationToken = default)
    {
        Trace(nameof(ListReviewComments), projectId);
        if (!TryParse(projectId, out var id)) return BadId(nameof(projectId));
        return Serialize(await Get<ListDebugPocCommentsQuery>().ExecuteAsync(id, cancellationToken));
    }

    [McpServerTool(Name = "list_system_logs", ReadOnly = true, Idempotent = true)]
    [Description("Application log entries (Warning and above by default) stored in the database, newest first, with exception stack traces. Optionally filtered to entries mentioning a project id and/or a search text.")]
    public async Task<string> ListSystemLogs(
        [Description("Project id (GUID) to filter on; omit for all projects.")] string? projectId = null,
        [Description("Minimum level: Warning (default), Error or Fatal.")] string? minimumLevel = null,
        [Description("Look back this many hours (default 72).")] int sinceHours = 72,
        [Description("Optional text to search in message, logger name and exception.")] string? search = null,
        [Description("Rows to return (1-200).")] int take = 50,
        CancellationToken cancellationToken = default)
    {
        Trace(nameof(ListSystemLogs), projectId);
        Guid? id = null;
        if (!string.IsNullOrWhiteSpace(projectId))
        {
            if (!TryParse(projectId, out var parsed)) return BadId(nameof(projectId));
            id = parsed;
        }
        var level = Enum.TryParse<SystemLogLevel>(minimumLevel, ignoreCase: true, out var l) ? l : SystemLogLevel.Warning;
        return Serialize(await Get<ListDebugSystemLogsQuery>().ExecuteAsync(id, level, sinceHours, search, take, cancellationToken));
    }

    private T Get<T>() where T : notnull => _services.GetRequiredService<T>();

    // Mỗi lời gọi một dòng log: endpoint này mở được hội thoại đã giải mã, nên phải tra được ai đọc gì, khi nào.
    private void Trace(string tool, string? args) =>
        _logger.LogInformation("Debug MCP tool {Tool} called ({Args})", tool, args);

    private static bool TryParse(string? value, out Guid id) => Guid.TryParse(value?.Trim(), out id);

    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json);

    private static string Error(string message) => Serialize(new { error = message });

    private static string BadId(string parameter) => Error($"'{parameter}' must be a GUID.");

    private static string NotFound(string what) => Error($"No {what} found.");
}
