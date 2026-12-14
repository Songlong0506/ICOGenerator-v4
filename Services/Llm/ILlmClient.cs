using ICOGenerator.Domain;
using ICOGenerator.Services.Llm.CallLogs;
using Microsoft.Extensions.AI;

namespace ICOGenerator.Services.Llm;

public interface ILlmClient
{
    /// <summary>
    /// Streams one chat completion, buffering the full text into the returned result. The call is logged to
    /// the DB (via the shared <see cref="ModelCallLoggingChatClient"/> middleware) using <paramref name="logContext"/>,
    /// so callers no longer log separately.
    /// </summary>
    /// <param name="onToken">
    /// Optional callback invoked for each content delta as it streams in from the model. Lets callers
    /// surface the model "typing" live (e.g. push to the browser via SSE). The full content is still
    /// returned in the result; passing null keeps the call buffered as before.
    /// </param>
    Task<LlmCallResult> ChatWithLogAsync(AiModel model, List<ChatMessage> messages, ModelCallLogContext logContext, Action<string>? onToken = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Như <see cref="ChatWithLogAsync(AiModel, List{ChatMessage}, ModelCallLogContext, Action{string}?, CancellationToken)"/>
    /// nhưng giới hạn output của lượt này ở <paramref name="maxOutputTokens"/> (thấp hơn trần tự tính theo
    /// context window thì mới có tác dụng). Dùng cho lượt sinh RẤT dài: một lời gọi stream quá lâu bị
    /// gateway/deadline cắt ngang và mất trắng, còn chạm trần token thì dừng sạch với
    /// <see cref="LlmCallResult.HitTokenLimit"/> = true và phần đã viết còn nguyên để viết tiếp.
    /// Mặc định (fake trong test) bỏ qua trần.
    /// </summary>
    Task<LlmCallResult> ChatWithLogAsync(AiModel model, List<ChatMessage> messages, ModelCallLogContext logContext, int maxOutputTokens, CancellationToken cancellationToken = default) =>
        ChatWithLogAsync(model, messages, logContext, null, cancellationToken);

    /// <summary>
    /// Like <see cref="ChatWithLogAsync"/> but asks the model for JSON and returns the deserialized value
    /// alongside the raw result. There is no per-model setting: every call starts at <c>response_format:
    /// json_schema</c> (derived from <typeparamref name="T"/>), and an endpoint that rejects it with a 400 naming
    /// <c>response_format</c> is retried at <c>json_object</c>, then with no <c>response_format</c> at all. The
    /// level an endpoint/model pair settled on is remembered for the life of the process. Every level streams,
    /// so <paramref name="onToken"/> keeps working.
    /// </summary>
    /// <returns>
    /// The raw call result plus the deserialized value, or <c>null</c> value when structured output was not
    /// used / not available / not parseable — in which case the caller parses <see cref="LlmCallResult.Content"/>
    /// with its existing parser.
    /// </returns>
    Task<(LlmCallResult Result, T? Value)> ChatStructuredAsync<T>(AiModel model, List<ChatMessage> messages, ModelCallLogContext logContext, Action<string>? onToken = null, CancellationToken cancellationToken = default) where T : class;
}
