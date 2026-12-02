using System.Collections.Concurrent;
using ICOGenerator.Domain;

namespace ICOGenerator.Services.Llm;

/// <summary>
/// Mức <c>response_format</c> của một lượt structured, xếp từ chặt nhất xuống. Đây là ba TẦNG NĂNG LỰC khác nhau
/// chứ không phải cờ bật/tắt: DeepSeek nhận <c>json_object</c> nhưng trả 400 <i>"This response_format type is
/// unavailable now"</i> với <c>json_schema</c>.
/// </summary>
public enum ResponseFormatLevel
{
    /// <summary>Schema sinh từ kiểu kết quả. OpenAI/Azure; client Anthropic dịch thành tool ép gọi, Claude Code CLI thành <c>--json-schema</c>.</summary>
    JsonSchema,

    /// <summary><c>{"type":"json_object"}</c> — bảo đảm cú pháp JSON, không bảo đảm schema.</summary>
    JsonObject,

    /// <summary>Không gửi <c>response_format</c>; JSON được bóc từ văn xuôi.</summary>
    None
}

/// <summary>
/// Nhớ trong process mức <c>response_format</c> mà từng cặp (endpoint, model) đã chứng tỏ nhận được. Không có
/// cấu hình nào cho việc này: mọi model mở đầu ở <see cref="ResponseFormatLevel.JsonSchema"/>, endpoint trả 400
/// nêu <c>response_format</c> thì hạ một bậc và nhớ, nên chỉ lượt đầu sau khi khởi động app tốn thêm round-trip.
/// Cùng khuôn với <see cref="AnthropicVertexChatClient.AcceptsForcedToolChoice"/>.
/// </summary>
internal static class ResponseFormatLevels
{
    private static readonly ConcurrentDictionary<string, ResponseFormatLevel> Lowered = new();

    public static ResponseFormatLevel For(AiModel model) =>
        Lowered.TryGetValue(Key(model), out var level) ? level : ResponseFormatLevel.JsonSchema;

    public static ResponseFormatLevel Below(ResponseFormatLevel level) =>
        level == ResponseFormatLevel.JsonSchema ? ResponseFormatLevel.JsonObject : ResponseFormatLevel.None;

    /// <summary>Ghi nhận endpoint chỉ kham nổi tới <paramref name="level"/>. Không bao giờ nâng lại mức đã hạ.</summary>
    public static void Remember(AiModel model, ResponseFormatLevel level) =>
        Lowered.AddOrUpdate(Key(model), level, (_, current) => current > level ? current : level);

    private static string Key(AiModel model) => $"{model.Endpoint?.Trim()}|{model.ModelId?.Trim()}";
}
