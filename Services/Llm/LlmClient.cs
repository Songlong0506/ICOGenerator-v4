using ICOGenerator.Domain;
using ICOGenerator.Services.Budget;
using ICOGenerator.Services.Llm.CallLogs;
using ICOGenerator.Services.Llm.Providers;
using Microsoft.Extensions.AI;
using ICOGenerator.Configuration;

namespace ICOGenerator.Services.Llm;

/// <summary>
/// Đường gọi LLM "một lượt hỏi–đáp" (BA chat, chắt lọc bộ nhớ, các cổng soát) — khác đường agent ở chỗ
/// KHÔNG có vòng lặp tool. Bản thân class chỉ còn phần điều phối; mọi việc nặng đã nằm ở chỗ khác:
/// <see cref="ModelCallPipeline"/> (dựng client + middleware + giữ kết quả), <see cref="EndpointQuirks"/>
/// (endpoint từ chối cái gì thì bỏ cái đó rồi thử lại) và <see cref="LlmJson"/> (đọc JSON model trả về).
/// </summary>
public class LlmClient : ILlmClient
{
    private readonly IChatClientFactory _chatClientFactory;
    private readonly IModelCallLogger _modelCallLogger;
    private readonly IBudgetGuard _budgetGuard;
    private readonly LlmSettings _settings;
    private readonly ILogger<LlmClient> _logger;
    private readonly ModelCallImageStore? _imageStore;

    // imageStore không bắt buộc để các test dựng tay LlmClient khỏi phải quan tâm tới việc lưu ảnh; app
    // thật luôn có (DI). Đây là đường DUY NHẤT hiện gửi ảnh cho model — tài liệu nguồn của BA chat và ảnh
    // chụp POC của bước chấm giao diện đều đi qua ChatStructuredAsync ở đây.
    public LlmClient(IChatClientFactory chatClientFactory, IModelCallLogger modelCallLogger, IBudgetGuard budgetGuard, LlmSettings settings, ILogger<LlmClient> logger, ModelCallImageStore? imageStore = null)
    {
        _chatClientFactory = chatClientFactory;
        _modelCallLogger = modelCallLogger;
        _budgetGuard = budgetGuard;
        _settings = settings;
        _logger = logger;
        _imageStore = imageStore;
    }

    public Task<LlmCallResult> ChatWithLogAsync(AiModel model, List<ChatMessage> messages, ModelCallLogContext logContext, Action<string>? onToken = null, CancellationToken cancellationToken = default) =>
        StreamWithRetryAsync(model, messages, logContext, onToken, responseFormat: null, cancellationToken);

    public Task<LlmCallResult> ChatWithLogAsync(AiModel model, List<ChatMessage> messages, ModelCallLogContext logContext, int maxOutputTokens, CancellationToken cancellationToken = default) =>
        StreamOnceAsync(model, messages, logContext, null, null, cancellationToken, maxOutputTokens);

    /// <summary>
    /// Lời đòi lại khi lượt structured trả về không có đối tượng JSON nào — xem <see cref="ChatStructuredAsync{T}"/>.
    /// </summary>
    internal const string JsonRetryDemand =
        "Lượt trả lời vừa rồi không phải một đối tượng JSON. Trả lời lại đúng nội dung đó dưới dạng MỘT đối "
        + "tượng JSON hợp lệ theo định dạng đã yêu cầu, không thêm chữ nào ngoài JSON.";

    /// <summary>
    /// Một lượt structured, cộng MỘT lần đòi lại khi model trả về không có đối tượng JSON nào.
    ///
    /// <para>
    /// Lưới đỡ chung cho mọi model và mọi mức <see cref="ResponseFormatLevel"/>: ở DeepSeek (chỉ
    /// <c>json_object</c>), ở Claude không nhận ép tool, hay ở lượt mà endpoint từ chối <c>response_format</c>, chỉ
    /// dẫn "trả JSON" chỉ là lời nhắc và model có thể bỏ qua. Không đòi lại thì parser của caller fallback về
    /// văn xuôi — lượt "thành công" nhưng mất hết chip, cờ <c>ready</c>, bảng.
    /// </para>
    ///
    /// <para>
    /// Đòi lại bằng cách NỐI lượt hỏng (vai assistant) + một lời đòi vào cuối, không dựng lại prompt: tiền tố
    /// dài giữ nguyên nên đọc được từ cache, và model thấy chính thứ mình vừa trả. Lần đòi lại KHÔNG stream:
    /// frame token chỉ cộng chữ vào bong bóng đang gõ, nối lần hai vào bản nháp của lần hỏng chỉ ra rác — bản
    /// chốt vẫn thay bản xem trước ở cuối lượt. Phản hồi bị CẮT (chạm trần token) không đòi lại: lần hai cũng
    /// cụt y như vậy. Lần đòi lại vẫn không có JSON (hoặc lỗi) thì trả kết quả lần đầu như trước.
    /// </para>
    /// </summary>
    public async Task<(LlmCallResult Result, T? Value)> ChatStructuredAsync<T>(AiModel model, List<ChatMessage> messages, ModelCallLogContext logContext, Action<string>? onToken = null, CancellationToken cancellationToken = default) where T : class
    {
        var first = await ChatStructuredOnceAsync<T>(model, messages, logContext, onToken, cancellationToken).ConfigureAwait(false);
        if (!LacksJsonObject(first.Result))
            return first;

        _logger.LogWarning(
            "Call {Purpose} to {ModelId} (response_format {Level}) returned no JSON object — "
            + "retrying once. Response head: {Head}",
            logContext.Purpose, model.ModelId, ResponseFormatLevels.For(model),
            first.Result.Content.Length > 200 ? first.Result.Content[..200] : first.Result.Content);

        var retryMessages = new List<ChatMessage>(messages);
        // Lượt rỗng thì không chép: message assistant rỗng bị nhiều endpoint từ chối thẳng.
        if (!string.IsNullOrWhiteSpace(first.Result.Content))
            retryMessages.Add(new ChatMessage(ChatRole.Assistant, first.Result.Content));
        retryMessages.Add(new ChatMessage(ChatRole.User, JsonRetryDemand));

        var retry = await ChatStructuredOnceAsync<T>(model, retryMessages, logContext, onToken: null, cancellationToken).ConfigureAwait(false);
        return retry.Result.IsSuccess && !LacksJsonObject(retry.Result) ? retry : first;
    }

    // Thành công, không bị cắt, mà không bóc ra được đối tượng JSON nào.
    private static bool LacksJsonObject(LlmCallResult result) =>
        result.IsSuccess && result.ErrorMessage is null && LlmJson.ExtractObject(result.Content).Length == 0;

    /// <summary>
    /// Một lời gọi structured ở mức <c>response_format</c> cao nhất mà endpoint đã chứng tỏ nhận được (xem
    /// <see cref="ResponseFormatLevels"/>): mở đầu ở <c>json_schema</c>, endpoint trả 400 nêu
    /// <c>response_format</c> thì hạ một bậc, NHỚ lại, rồi gửi lại ngay. Ở mọi mức, parser của caller vẫn là
    /// lưới đỡ khi JSON không khớp kiểu mong đợi.
    /// </summary>
    private async Task<(LlmCallResult Result, T? Value)> ChatStructuredOnceAsync<T>(AiModel model, List<ChatMessage> messages, ModelCallLogContext logContext, Action<string>? onToken, CancellationToken cancellationToken) where T : class
    {
        var level = ResponseFormatLevels.For(model);
        while (true)
        {
            var sent = level;
            // DeepSeek (và json_object của chính OpenAI) từ chối request nếu prompt không có chữ "json". Mọi prompt
            // sau một lời gọi structured hiện đều có, nhưng prompt được sửa tay: bỏ tham số cho lượt này thay vì
            // đốt một round-trip vào một cú 400 chắc chắn. Không nhớ — lỗi nằm ở prompt, không ở endpoint.
            if (sent == ResponseFormatLevel.JsonObject && !EndpointQuirks.MentionsJson(messages))
            {
                _logger.LogWarning(
                    "Call {Purpose} to {ModelId} would use JSON mode but its prompt does not contain the word \"json\" — "
                    + "skipping response_format for this call. Mention \"return JSON\" in the prompt to re-enable it.",
                    logContext.Purpose, model.ModelId);
                sent = ResponseFormatLevel.None;
            }

            var result = await StreamWithRetryAsync(model, messages, logContext, onToken, ResponseFormatFor<T>(sent), cancellationToken).ConfigureAwait(false);
            if (sent == ResponseFormatLevel.None)
                return (result, Deserialize<T>(result));

            if (EndpointQuirks.RejectedResponseFormat(result))
            {
                level = ResponseFormatLevels.Below(sent);
                ResponseFormatLevels.Remember(model, level);
                LogResponseFormatRejected(model, sent, level, result);
                continue;
            }

            // Endpoint nhận request rồi ĐỨT GIỮA CHỪNG, không mã HTTP nào (HttpIOException: The response ended
            // prematurely) — thường do decoding bị ép theo schema kéo dài quá timeout của gateway đứng trước, hoặc
            // server tự chết vì chính lượt sinh đó. Cứu lượt này bằng một lần gửi lại không kèm response_format,
            // nhưng KHÔNG hạ mức: đứt kết nối có thể chỉ là chuyện của một lượt dài.
            if (EndpointQuirks.RequestNeverReachedModel(result))
            {
                _logger.LogWarning(
                    "Call {Purpose} to {ModelId} with response_format {Level} was cut off midway (the endpoint accepted "
                    + "the request then closed the connection, no HTTP status) — retrying WITHOUT response_format, over "
                    + "streaming. Error: {Error}",
                    logContext.Purpose, model.ModelId, sent, result.ErrorMessage);
                result = await StreamWithRetryAsync(model, messages, logContext, onToken, responseFormat: null, cancellationToken).ConfigureAwait(false);
            }

            // 200 mà JSON không khớp T → value null → caller tự parse result.Content.
            return (result, Deserialize<T>(result));
        }
    }

    /// <summary>
    /// <c>json_schema</c> sinh từ <typeparamref name="T"/> — đúng schema mà <c>GetResponseAsync&lt;T&gt;</c> của
    /// Microsoft.Extensions.AI vẫn gửi, chỉ khác là đi đường STREAM. Không dùng round-trip đó dù tiện hơn: lời
    /// gọi không stream giữ kết nối IM LẶNG — chưa có cả header — suốt lúc model sinh, và gateway/proxy đứng
    /// trước endpoint cắt nó sau ~30s (<c>HttpIOException: The response ended prematurely</c>).
    /// </summary>
    private static ChatResponseFormat? ResponseFormatFor<T>(ResponseFormatLevel level) => level switch
    {
        ResponseFormatLevel.JsonSchema => ChatResponseFormat.ForJsonSchema<T>(),
        ResponseFormatLevel.JsonObject => ChatResponseFormat.Json,
        _ => null
    };

    // ── Đường stream (mọi mức đều đi đường này) ─────────────────────────────────────────────────────────

    // The streaming call plus the text-only-endpoint retry, shared by the plain chat path and both JSON levels
    // (which only differ by the response_format they ask for).
    private async Task<LlmCallResult> StreamWithRetryAsync(AiModel model, List<ChatMessage> messages, ModelCallLogContext logContext, Action<string>? onToken, ChatResponseFormat? responseFormat, CancellationToken cancellationToken)
    {
        var result = await StreamOnceAsync(model, messages, logContext, onToken, responseFormat, cancellationToken).ConfigureAwait(false);

        if (ShouldRetryWithoutImages(model, messages, result))
        {
            result = await StreamOnceAsync(model, EndpointQuirks.WithoutImageContent(messages), logContext, onToken, responseFormat, cancellationToken).ConfigureAwait(false);
            result.ImagesDropped = true;
        }

        return result;
    }

    private Task<LlmCallResult> StreamOnceAsync(AiModel model, List<ChatMessage> messages, ModelCallLogContext logContext, Action<string>? onToken, ChatResponseFormat? responseFormat, CancellationToken cancellationToken, int? maxOutputTokens = null) =>
        NewPipeline(model, logContext).StreamAsync(
            messages,
            new ChatOptions { ResponseFormat = responseFormat, MaxOutputTokens = maxOutputTokens },
            onToken,
            cancellationToken);

    // ── Gửi lại KHÔNG kèm ảnh ────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Vì sao lượt CÓ ẢNH này đáng được gửi lại mà bỏ phần ảnh (null = không đáng). Hai lý do, và cả hai
    /// đều KHÔNG cứu được bằng cách thử lại y nguyên:
    /// <list type="bullet">
    ///   <item>endpoint từ chối thẳng content ảnh (model bị tick nhầm SupportsVision);</item>
    ///   <item>request chết ở tầng truyền tải, không có mã HTTP nào — với lượt mang ảnh thì gần như luôn là
    ///         body base64 quá lớn so với trần của gateway/proxy (xem
    ///         <see cref="EndpointQuirks.RequestNeverReachedModel"/>).</item>
    /// </list>
    /// Cả hai đều chỉ đáng thử lại khi lượt THẬT SỰ có ảnh — bỏ ảnh khỏi một lượt text thuần thì lần hai
    /// giống hệt lần một, chỉ tốn thêm một round-trip.
    /// </summary>
    private static string? ImageDropReason(IEnumerable<ChatMessage> messages, LlmCallResult result)
    {
        if (!EndpointQuirks.ContainsImageContent(messages))
            return null;
        if (EndpointQuirks.RejectedImageContent(result))
            return "vision";
        return EndpointQuirks.RequestNeverReachedModel(result) ? "transport" : null;
    }

    private bool ShouldRetryWithoutImages(AiModel model, IEnumerable<ChatMessage> messages, LlmCallResult result)
    {
        switch (ImageDropReason(messages, result))
        {
            case "vision":
                LogVisionMisconfigured(model);
                return true;
            case "transport":
                LogPayloadUndeliverable(model, result);
                return true;
            default:
                return false;
        }
    }

    // ── Hạ tầng dùng chung ───────────────────────────────────────────────────────────────────────────

    // Mỗi lời gọi một đường ống mới: ModelCallLoggingChatClient đếm bước theo instance, nên lời gọi một
    // phát ăn ngay ở đây luôn là bước 1 — không lẫn số bước sang lời gọi kế tiếp.
    private ModelCallPipeline NewPipeline(AiModel model, ModelCallLogContext logContext) =>
        new(_chatClientFactory, model, _modelCallLogger, logContext,
            new ModelCallOptions(_settings.RequestTimeoutSeconds, ThrowOnFailure: false) { BudgetGuard = _budgetGuard },
            _imageStore);

    // Shared last step of the JSON levels: pull the object out of the reply text (tolerating a ```json fence
    // or chatter around it, which json_object already prevents but None/degraded replies don't) and read it
    // into T. Anything unparseable is a null value, i.e. "caller, use your own parser" — including a reply
    // whose field names are entirely foreign to T (requireKnownProperty), which would otherwise deserialize
    // into an all-defaults object and look like a parse success.
    private static T? Deserialize<T>(LlmCallResult result) where T : class =>
        result.IsSuccess ? LlmJson.TryDeserialize<T>(result.Content, requireKnownProperty: true) : null;

    private void LogResponseFormatRejected(AiModel model, ResponseFormatLevel rejected, ResponseFormatLevel next, LlmCallResult result) =>
        _logger.LogWarning(
            "Model {ModelId} rejected response_format {Rejected} — retrying at {Next} and remembering it for this "
            + "endpoint until the app restarts. Error: {Error}",
            model.ModelId, rejected, next, result.ResponseText);

    private void LogPayloadUndeliverable(AiModel model, LlmCallResult result) =>
        _logger.LogWarning(
            "Call with IMAGES to {ModelId} did not reach the endpoint (transport-level error, no HTTP status) — "
            + "resending WITHOUT images. Images travel as base64, so a few screenshots can push the request "
            + "to tens of MB; if this repeats, lower Llm:SourceUpload:MaxTotalImageBytes "
            + "to fit the body limit of the gateway in front of the endpoint. Error: {Error}",
            model.ModelId, result.ErrorMessage);

    private void LogVisionMisconfigured(AiModel model) =>
        _logger.LogWarning(
            "Model {ModelId} rejected image content (image_url) although SupportsVision is on — retrying without images. Turn off SupportsVision for this model on the Models page to silence this warning.",
            model.ModelId);
}

public class LlmCallResult
{
    public string Content { get; set; } = string.Empty;
    public string RequestJson { get; set; } = string.Empty;
    public string ResponseText { get; set; } = string.Empty;
    public string? ErrorMessage { get; set; }
    public string ModelId { get; set; } = string.Empty;

    /// <summary>Endpoint của bản ghi AiModel phục vụ lời gọi (đã Trim) — vào <c>AgentModelCallLog.Endpoint</c>.</summary>
    public string Endpoint { get; set; } = string.Empty;
    public int PromptTokens { get; set; }

    /// <summary>
    /// Phần của <see cref="PromptTokens"/> mà provider phục vụ từ CACHE prompt (đã nằm trong PromptTokens,
    /// không cộng thêm). Chỉ có khi endpoint trả <c>prompt_tokens_details.cached_tokens</c> — server
    /// OpenAI-compatible/local không trả thì để 0. Đơn giá của phần này rẻ hơn hẳn phần input thường
    /// (OpenAI/DeepSeek: ~1/10), nên bỏ qua nó là báo chi phí đắt hơn hóa đơn thật — xem <see cref="LlmCost"/>.
    /// </summary>
    public int CachedPromptTokens { get; set; }

    /// <summary>
    /// Phần của <see cref="PromptTokens"/> provider vừa GHI vào cache ở lời gọi này (Anthropic:
    /// <c>cache_creation_input_tokens</c>, đi qua <see cref="AnthropicVertexChatClient.CacheCreationInputTokensKey"/>). Tách rời
    /// với <see cref="CachedPromptTokens"/>: một token hoặc đọc từ cache, hoặc vừa ghi vào, hoặc là input thường.
    /// 0 khi endpoint không báo.
    /// </summary>
    public int CacheWritePromptTokens { get; set; }

    public int CompletionTokens { get; set; }
    public int TotalTokens { get; set; }
    public long DurationMs { get; set; }

    /// <summary>
    /// Lời gọi streaming: mili-giây tới lần nhận dữ liệu đầu tiên. Null khi lời gọi không stream, hoặc stream
    /// mà không nhận được byte nào cho tới lúc kết thúc (phân biệt bằng <see cref="MaxStreamGapMs"/>) — xem
    /// <see cref="StreamTiming"/>.
    /// </summary>
    public long? FirstByteMs { get; set; }

    /// <summary>
    /// Lời gọi streaming: khoảng lặng dài nhất giữa hai lần nhận dữ liệu (tính cả sự kiện <c>ping</c> của
    /// Anthropic), gồm cả khoảng từ lần nhận cuối tới lúc lời gọi kết thúc. Null khi lời gọi không stream.
    /// Có số mà <see cref="FirstByteMs"/> null ⇒ stream không nhận được byte nào, số này = cả thời lượng.
    /// </summary>
    public long? MaxStreamGapMs { get; set; }

    public int? HttpStatusCode { get; set; }
    public bool IsSuccess { get; set; }

    /// <summary>
    /// Lời gọi chết ở tầng TRUYỀN TẢI: request không hề tới được model (kết nối bị từ chối, bị đứt giữa lúc
    /// đẩy body, DNS/TLS hỏng) nên KHÔNG có mã HTTP nào. Khác hẳn "model/endpoint trả lỗi" — chỗ đó có
    /// <see cref="HttpStatusCode"/> và một thông điệp nói rõ tham số nào sai. Phân biệt được hai thứ này là
    /// điều kiện để <see cref="LlmClient"/> biết khi nào nên gửi lại lượt mà BỎ phần ảnh: body vài chục MB
    /// base64 bị proxy/gateway chặn cũng rơi vào đây, và đó là lượt duy nhất còn cứu được bằng cách bỏ ảnh.
    /// </summary>
    public bool TransportFailure { get; set; }

    /// <summary>Cỡ gói tin ước lượng của request (byte) — xem <c>ModelCallRequestPreview.ApproxBodyBytes</c>.</summary>
    public long ApproxRequestBytes { get; set; }

    /// <summary>
    /// Lượt này rốt cuộc đi ra KHÔNG kèm ảnh dù caller có gửi ảnh (endpoint từ chối content ảnh, hoặc body
    /// quá lớn nên phải gửi lại bản text). Caller PHẢI xem cờ này trước khi "khóa" nội dung hình thành chữ
    /// (<c>ProjectSourceFile.VisionSummary</c>): model chưa hề nhìn thấy tấm nào, mọi mô tả hình ở lượt này
    /// là bịa — khóa lại là mất vĩnh viễn đường nhìn lại ảnh.
    /// </summary>
    public bool ImagesDropped { get; set; }

    /// <summary>
    /// Model dừng vì chạm trần token output (finish_reason=length): <see cref="Content"/> là phần đã viết
    /// được, bị cắt giữa chừng. Caller cần câu trả lời trọn vẹn thì gọi tiếp để model viết nối.
    /// </summary>
    public bool HitTokenLimit { get; set; }

    /// <summary>
    /// Các ẢNH thực sự đi kèm lượt gọi này, theo đúng thứ tự chúng nằm trong <see cref="RequestJson"/>.
    /// Rỗng ở tuyệt đại đa số lời gọi (chỉ chat BA có tài liệu nguồn và lượt chấm giao diện POC mới có ảnh).
    /// Bytes đi cùng kết quả tới <see cref="IModelCallLogger"/> để lưu ra đĩa rồi thôi — KHÔNG vào DB.
    /// </summary>
    public IReadOnlyList<ModelCallImage> RequestImages { get; set; } = Array.Empty<ModelCallImage>();
}
