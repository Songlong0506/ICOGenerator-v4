using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;

namespace ICOGenerator.Services.Llm.Providers;

/// <summary>
/// Phần chung của hai client nói định dạng nội dung của Anthropic (<see cref="AnthropicVertexChatClient"/> gửi qua
/// Messages API, <see cref="ClaudeCodeChatClient"/> gửi qua stdin của Claude Code CLI): block text/ảnh/PDF, chữ của
/// một kết quả tool, và danh sách tool được quảng bá. Cách hai bên chở LỜI GỌI tool thì khác nhau có chủ ý (block
/// <c>tool_use</c> thật ở một bên, thẻ văn bản ở bên kia) nên vẫn nằm ở từng client.
/// </summary>
internal static class AnthropicContentBlocks
{
    private static readonly JsonSerializerOptions ArgumentJson = AIJsonUtilities.DefaultOptions;

    public static JsonObject Text(string text) => new() { ["type"] = "text", ["text"] = text };

    /// <summary>Block ảnh/PDF nhúng base64 (<c>image</c> / <c>document</c>); kiểu dữ liệu khác → <c>null</c>.</summary>
    public static JsonObject? Media(DataContent data)
    {
        var type = data.HasTopLevelMediaType("image") ? "image"
            : data.MediaType == "application/pdf" ? "document"
            : null;
        if (type == null)
            return null;

        return new JsonObject
        {
            ["type"] = type,
            ["source"] = new JsonObject
            {
                ["type"] = "base64",
                ["media_type"] = data.MediaType,
                ["data"] = Convert.ToBase64String(data.Data.Span),
            },
        };
    }

    /// <summary>Block ảnh theo URL; URI không phải ảnh → <c>null</c>.</summary>
    public static JsonObject? ImageUrl(UriContent uri) => uri.HasTopLevelMediaType("image")
        ? new JsonObject
        {
            ["type"] = "image",
            ["source"] = new JsonObject { ["type"] = "url", ["url"] = uri.Uri.ToString() },
        }
        : null;

    /// <summary>Chữ của một kết quả tool: chuỗi giữ nguyên, JSON chuỗi bóc ra, còn lại serialize; lỗi → thông điệp lỗi.</summary>
    public static string ToolResultText(FunctionResultContent result) => result.Result switch
    {
        null => result.Exception?.Message ?? string.Empty,
        string text => text,
        JsonElement element => element.ValueKind == JsonValueKind.String ? element.GetString() ?? string.Empty : element.GetRawText(),
        var other => JsonSerializer.Serialize(other, ArgumentJson),
    };

    /// <summary>Các tool được quảng bá cho model — rỗng khi caller tắt tool (<see cref="NoneChatToolMode"/>).</summary>
    public static List<AIFunctionDeclaration> AdvertisedFunctions(ChatOptions? options) =>
        options is null || (options.ToolMode is NoneChatToolMode)
            ? []
            : options.Tools?.OfType<AIFunctionDeclaration>().ToList() ?? [];
}
