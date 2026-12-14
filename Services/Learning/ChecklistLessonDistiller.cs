using System.Text;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Domain;
using ICOGenerator.Services.Llm;
using Microsoft.Extensions.AI;
using ICOGenerator.Services.Llm.CallLogs;

namespace ICOGenerator.Services.Learning;

/// <summary>
/// Lời gọi LLM chung của ba vòng học (<see cref="ChecklistGapMemoryService"/>, <see cref="PocFeedbackMemoryService"/>,
/// <see cref="StageRevisionMemoryService"/>): cùng một kiểu đầu ra <see cref="ChecklistLessonSet"/>, cùng một đường
/// lùi khi structured output không có, và cùng một quy ước "đọc không nổi thì coi như không học được gì".
///
/// <para>
/// Mỗi service chỉ còn giữ phần RIÊNG của nó: gom bằng chứng nào, dựng đoạn bằng chứng ra sao, và con trỏ/cờ hàng
/// đợi dời thế nào — phần đó khác nhau có chủ ý theo nguồn bằng chứng.
/// </para>
/// </summary>
public static class ChecklistLessonDistiller
{
    /// <summary>
    /// Mở đầu tin nhắn bằng ngữ cảnh harvest (checklist đang có + danh sách cấm) — để model biết điều gì đã học
    /// rồi. Ngữ cảnh rỗng thì không ghi gì.
    /// </summary>
    public static void AppendContext(StringBuilder sb, ChecklistHarvestContext context)
    {
        if (context.Text.Length == 0)
            return;
        sb.AppendLine(context.Text);
        sb.AppendLine();
    }

    /// <summary>
    /// Gọi model với prompt hệ thống <paramref name="systemPrompt"/> và tin nhắn bằng chứng <paramref name="evidence"/>.
    /// Trả <c>null</c> khi lời gọi lỗi (fail-open: caller giữ nguyên hàng đợi, task sau thử lại). Gọi được nhưng
    /// phản hồi không đọc nổi thì trả bộ RỖNG — caller vẫn dọn hàng đợi: bằng chứng này đã tiêu một lời gọi, thử
    /// lại ở vòng sau chỉ tốn thêm mà không khá hơn.
    /// </summary>
    public static async Task<ChecklistLessonSet?> DistillAsync(
        ILlmClient llm,
        ILogger logger,
        AiModel model,
        string systemPrompt,
        string evidence,
        ModelCallLogContext logContext,
        CancellationToken cancellationToken)
    {
        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, systemPrompt),
            new(ChatRole.User, evidence)
        };

        var (result, structured) = await llm.ChatStructuredAsync<ChecklistLessonSet>(
            model, messages, logContext, cancellationToken: cancellationToken);

        if (!result.IsSuccess)
            return null;

        var lessons = structured ?? LlmJson.TryDeserialize<ChecklistLessonSet>(result.Content, requireKnownProperty: true);
        if (lessons != null)
            return lessons;

        logger.LogWarning("{Purpose} harvest for project {ProjectId} returned unparseable output.",
            logContext.Purpose, logContext.ProjectId);
        return new ChecklistLessonSet();
    }
}
