using ICOGenerator.Data;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.DebugInspection;

/// <summary>
/// Debug MCP: request (JSON gửi model — prompt hệ thống, lịch sử, tool) hoặc response của MỘT lời gọi model,
/// theo cửa sổ ký tự. Đã giải mã (hai cột này mã hoá at-rest như hội thoại).
/// </summary>
public class GetDebugModelCallQuery
{
    public const string RequestPart = "request";
    public const string ResponsePart = "response";

    private readonly AppDbContext _db;

    public GetDebugModelCallQuery(AppDbContext db) => _db = db;

    /// <returns>null khi không có lời gọi.</returns>
    public async Task<DebugModelCallDetail?> ExecuteAsync(
        Guid callId, string? part, int offset, int maxChars, CancellationToken cancellationToken = default)
    {
        var call = await _db.AgentModelCallLogs.AsNoTracking().FirstOrDefaultAsync(c => c.Id == callId, cancellationToken);
        if (call == null)
            return null;

        var isResponse = string.Equals(part?.Trim(), ResponsePart, StringComparison.OrdinalIgnoreCase);
        var summary = new DebugModelCallSummary(
            call.Id, call.CreatedAt, call.AgentName, call.ModelId, call.Purpose, call.Step, call.WorkflowRunId,
            call.IsSuccess, call.HttpStatusCode, call.ErrorMessage, call.PromptTokens, call.CachedPromptTokens,
            call.CacheWritePromptTokens, call.CompletionTokens, call.DurationMs, call.FirstByteMs, call.MaxStreamGapMs);

        return new DebugModelCallDetail(
            call.ProjectId,
            summary,
            isResponse ? ResponsePart : RequestPart,
            DebugTextWindow.Create(isResponse ? call.ResponseText : call.RequestJson, offset, maxChars));
    }
}

public sealed record DebugModelCallDetail(Guid ProjectId, DebugModelCallSummary Call, string Part, DebugTextWindow Content);
