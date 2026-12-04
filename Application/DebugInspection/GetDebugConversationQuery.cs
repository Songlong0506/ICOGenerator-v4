using ICOGenerator.Data;
using Microsoft.EntityFrameworkCore;

namespace ICOGenerator.Application.DebugInspection;

/// <summary>
/// Debug MCP: hội thoại user ↔ agent (chủ yếu là BA) của một dự án theo thứ tự thời gian, có phân trang.
/// Đọc qua EF nên nội dung đã được GIẢI MÃ (cột tin nhắn mã hoá at-rest — đọc thẳng bằng SQL chỉ thấy
/// <c>enc:v1:…</c>). Mỗi tin cắt ở <c>maxCharsPerMessage</c>; cần nguyên văn một tin dài thì gọi lại với
/// <c>skip</c> trỏ đúng tin đó và trần lớn hơn.
/// </summary>
public class GetDebugConversationQuery
{
    private const int MaxTake = 200;
    private const int SidePreviewChars = 1_500;

    private readonly AppDbContext _db;

    public GetDebugConversationQuery(AppDbContext db) => _db = db;

    public async Task<DebugConversationPage> ExecuteAsync(
        Guid projectId, int skip, int take, bool includeArchived, int maxCharsPerMessage,
        CancellationToken cancellationToken = default)
    {
        skip = Math.Max(0, skip);
        take = Math.Clamp(take, 1, MaxTake);
        maxCharsPerMessage = maxCharsPerMessage <= 0
            ? 4_000
            : Math.Min(maxCharsPerMessage, DebugTextWindow.MaxMaxChars);

        // Global filter của AgentConversation ẩn tin đã archive ⇒ bỏ filter rồi tự lọc theo includeArchived.
        var query = _db.AgentConversations.AsNoTracking().IgnoreQueryFilters().Where(c => c.ProjectId == projectId);
        if (!includeArchived)
            query = query.Where(c => c.ArchivedAt == null);

        var total = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderBy(c => c.CreatedAt)
            .Skip(skip)
            .Take(take)
            .Select(c => new
            {
                c.Id, c.CreatedAt, c.Role, Agent = c.Agent.RoleKey, c.Message, c.Suggestions, c.Questions,
                c.ColumnMap, c.FlowMap, c.Attachments, c.ReadinessVerified, c.SourceRequested, c.MentionsSource,
                c.OffTopic, c.ArchivedAt,
            })
            .ToListAsync(cancellationToken);

        var messages = rows.Select((c, i) => new DebugConversationMessage(
                skip + i, c.Id, c.CreatedAt, c.Role, c.Agent.ToString(),
                c.Message.Length,
                DebugTextWindow.Preview(c.Message, maxCharsPerMessage),
                NullIfEmpty(DebugTextWindow.Preview(c.Suggestions, SidePreviewChars)),
                NullIfEmpty(DebugTextWindow.Preview(c.Questions, SidePreviewChars)),
                NullIfEmpty(DebugTextWindow.Preview(c.ColumnMap, SidePreviewChars)),
                NullIfEmpty(DebugTextWindow.Preview(c.FlowMap, SidePreviewChars)),
                NullIfEmpty(DebugTextWindow.Preview(c.Attachments, SidePreviewChars)),
                c.ReadinessVerified, c.SourceRequested, c.MentionsSource, c.OffTopic, c.ArchivedAt))
            .ToList();

        return new DebugConversationPage(total, skip, messages, skip + messages.Count < total ? skip + messages.Count : null);
    }

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;
}

public sealed record DebugConversationPage(
    int Total, int Skip, IReadOnlyList<DebugConversationMessage> Messages, int? NextSkip);

public sealed record DebugConversationMessage(
    int Index,
    Guid Id,
    DateTime CreatedAt,
    string Role,
    string Agent,
    int MessageChars,
    string Message,
    string? Suggestions,
    string? Questions,
    string? ColumnMap,
    string? FlowMap,
    string? Attachments,
    bool ReadinessVerified,
    bool SourceRequested,
    bool MentionsSource,
    bool OffTopic,
    DateTime? ArchivedAt);
