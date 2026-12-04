using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Services.Artifacts;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.DebugInspection;

/// <summary>
/// Debug MCP: bức tranh tổng của MỘT dự án trong một lần gọi — đủ để client biết nên đào tiếp vào đâu
/// (tài liệu nào, run nào lỗi, purpose nào tốn token/chậm, trạng thái nội bộ nào nặng). Chỉ trả số liệu và
/// định danh, KHÔNG trả nội dung dài; nội dung đi qua các query đọc chi tiết.
/// <para>Thông tin xác thực Git của dự án (<c>GitUsername</c>, <c>GitAccessToken</c>) không bao giờ được trả.</para>
/// </summary>
public class GetDebugProjectOverviewQuery
{
    private readonly AppDbContext _db;
    private readonly WorkspacePathResolver _paths;

    public GetDebugProjectOverviewQuery(AppDbContext db, WorkspacePathResolver paths)
    {
        _db = db;
        _paths = paths;
    }

    public async Task<DebugProjectOverview?> ExecuteAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        var p = await _db.Projects.AsNoTracking().FirstOrDefaultAsync(x => x.Id == projectId, cancellationToken);
        if (p == null)
            return null;

        var folder = WorkspacePathResolver.GetWorkspaceFolder(p.Id, p.Name);
        bool workspaceExists;
        try { workspaceExists = Directory.Exists(_paths.GetProjectWorkspacePath(folder)); }
        catch (InvalidOperationException) { workspaceExists = false; }

        var documents = await _db.ProjectDocuments.AsNoTracking()
            .Where(d => d.ProjectId == projectId)
            .OrderBy(d => d.Folder).ThenBy(d => d.CreatedAt)
            .Select(d => new DebugDocumentSummary(
                d.Id, d.Folder, d.VersionName, d.FileName, d.Content.Length, d.FilePath, d.Revisions.Count, d.CreatedAt))
            .ToListAsync(cancellationToken);

        var runs = await _db.WorkflowRuns.AsNoTracking()
            .Where(r => r.ProjectId == projectId)
            .OrderBy(r => r.CreatedAt)
            .Select(r => new DebugWorkflowRunSummary(
                r.Id, r.Kind.ToString(), r.Name, r.Status.ToString(), r.CurrentStage.ToString(),
                r.CreatedAt, r.StartedAt, r.FinishedAt, r.AgentTasks.Count))
            .ToListAsync(cancellationToken);

        // Trạng thái lưu dạng chuỗi ⇒ nhóm ở bộ nhớ (vài trăm dòng mỗi dự án là cùng).
        var taskStatuses = (await _db.AgentTasks.AsNoTracking()
                .Where(t => t.ProjectId == projectId)
                .Select(t => t.Status)
                .ToListAsync(cancellationToken))
            .GroupBy(s => s.ToString())
            .ToDictionary(g => g.Key, g => g.Count());

        var callRows = await _db.AgentModelCallLogs.AsNoTracking()
            .Where(c => c.ProjectId == projectId)
            .Select(c => new
            {
                c.Purpose, c.IsSuccess, c.PromptTokens, c.CachedPromptTokens, c.CompletionTokens, c.DurationMs,
            })
            .ToListAsync(cancellationToken);
        var callsByPurpose = callRows
            .GroupBy(c => string.IsNullOrEmpty(c.Purpose) ? "(none)" : c.Purpose)
            .Select(g => new DebugModelCallStats(
                g.Key,
                g.Count(),
                g.Count(c => !c.IsSuccess),
                g.Sum(c => (long)c.PromptTokens),
                g.Sum(c => (long)c.CachedPromptTokens),
                g.Sum(c => (long)c.CompletionTokens),
                (long)g.Average(c => c.DurationMs),
                g.Max(c => c.DurationMs)))
            .OrderByDescending(s => s.PromptTokens + s.CompletionTokens)
            .ToList();

        // IgnoreQueryFilters: global filter ẩn tin đã archive, mà ở đây cần đếm cả hai.
        var conversation = _db.AgentConversations.IgnoreQueryFilters().Where(c => c.ProjectId == projectId);
        var messageCount = await conversation.CountAsync(cancellationToken);
        var archivedCount = await conversation.CountAsync(c => c.ArchivedAt != null, cancellationToken);
        var pocCommentStatuses = (await _db.PocComments.AsNoTracking()
                .Where(c => c.ProjectId == projectId)
                .Select(c => c.Status)
                .ToListAsync(cancellationToken))
            .GroupBy(s => s.ToString())
            .ToDictionary(g => g.Key, g => g.Count());

        var stateSizes = GetDebugProjectStateQuery.Fields
            .ToDictionary(f => f.Key, f => f.Value(p)?.Length ?? 0);

        return new DebugProjectOverview(
            p.Id, p.Name, p.Description, p.CreatedAt, p.CreatedByUsername, p.OrgUnitCode,
            folder, workspaceExists,
            GitUrlWithoutCredentials(p.BackendGitUrl), GitUrlWithoutCredentials(p.FrontendGitUrl), p.GitBaseBranch,
            HasGitToken: !string.IsNullOrEmpty(p.GitAccessToken),
            p.IsUseBoschTemplate, p.PocAcceptedAtUtc, p.PocAcceptedBy,
            new DebugConversationCounters(
                messageCount, archivedCount, p.ConversationStartedAtUtc, p.SummarizedTurnCount,
                p.BriefApprovedTurnCount, p.CoverageHarvestedTurnCount, p.UxDesignedTurnCount),
            stateSizes, documents, runs, taskStatuses, callsByPurpose, pocCommentStatuses);
    }

    /// <summary>Bỏ phần <c>user:password@</c> nếu ai đó dán URL Git có kèm token.</summary>
    internal static string? GitUrlWithoutCredentials(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.UserInfo.Length == 0)
            return url;
        return new UriBuilder(uri) { UserName = string.Empty, Password = string.Empty }.Uri.ToString();
    }
}

public sealed record DebugProjectOverview(
    Guid Id,
    string Name,
    string Description,
    DateTime CreatedAt,
    string? CreatedBy,
    string? OrgUnitCode,
    string WorkspaceFolder,
    bool WorkspaceExists,
    string? BackendGitUrl,
    string? FrontendGitUrl,
    string? GitBaseBranch,
    bool HasGitToken,
    bool IsUseBoschTemplate,
    DateTime? PocAcceptedAtUtc,
    string? PocAcceptedBy,
    DebugConversationCounters Conversation,
    IReadOnlyDictionary<string, int> StateFieldSizes,
    IReadOnlyList<DebugDocumentSummary> Documents,
    IReadOnlyList<DebugWorkflowRunSummary> WorkflowRuns,
    IReadOnlyDictionary<string, int> AgentTaskStatuses,
    IReadOnlyList<DebugModelCallStats> ModelCallsByPurpose,
    IReadOnlyDictionary<string, int> PocCommentStatuses);

public sealed record DebugConversationCounters(
    int Messages, int ArchivedMessages, DateTime? StartedAtUtc, int SummarizedTurnCount,
    int BriefApprovedTurnCount, int CoverageHarvestedTurnCount, int UxDesignedTurnCount);

public sealed record DebugDocumentSummary(
    Guid Id, string Folder, string VersionName, string FileName, int ContentChars, string? FilePath,
    int Revisions, DateTime CreatedAt);

public sealed record DebugWorkflowRunSummary(
    Guid Id, string Kind, string Name, string Status, string CurrentStage,
    DateTime CreatedAt, DateTime? StartedAt, DateTime? FinishedAt, int Tasks);

public sealed record DebugModelCallStats(
    string Purpose, int Calls, int Failed, long PromptTokens, long CachedPromptTokens, long CompletionTokens,
    long AvgDurationMs, long MaxDurationMs);
