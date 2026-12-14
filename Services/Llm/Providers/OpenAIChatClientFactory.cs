using System.ClientModel;
using System.ClientModel.Primitives;
using ICOGenerator.Domain;
using Microsoft.Extensions.AI;
using OpenAI;
using ICOGenerator.Configuration;

namespace ICOGenerator.Services.Llm.Providers;

/// <summary>
/// Creates an OpenAI-compatible <see cref="IChatClient"/> per <see cref="AiModel"/>. Endpoint, model id
/// and API key live in the DB and are edited in the UI, so they vary per call — a lightweight OpenAI
/// client is built each time. The expensive resource (the pooled <see cref="HttpMessageHandler"/>) is
/// still shared via <see cref="IHttpClientFactory"/>, keyed by whether the endpoint is local (direct)
/// or remote (proxied), preserving the previous proxy behaviour.
/// <para>
/// Ngoại lệ duy nhất: endpoint Claude trên Vertex AI (<c>…/publishers/anthropic</c>) không có bản tương thích
/// OpenAI, nên được giao cho <see cref="AnthropicVertexChatClient"/> — vẫn đi trên cùng HttpClient đặt tên
/// (cùng lựa chọn proxy) và cùng chính sách thử lại.
/// </para>
/// <para>
/// Endpoint <c>claude-code://…</c> không phải HTTP: model đó chạy qua Claude Code CLI đã đăng nhập trên máy
/// (gói Pro/Max của người chạy máy), giao cho <see cref="ClaudeCodeChatClient"/>.
/// </para>
/// </summary>
public class OpenAIChatClientFactory : IChatClientFactory
{
    // Named handler pools registered in DI; the proxy choice is baked into each handler.
    public const string DirectClientName = "llm-direct";
    public const string ProxiedClientName = "llm-proxied";

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IClaudeCodeRunner _claudeCode;
    private readonly ILoggerFactory? _loggerFactory;

    public OpenAIChatClientFactory(IHttpClientFactory httpClientFactory, LlmSettings? settings = null,
        IClaudeCodeRunner? claudeCode = null, ILoggerFactory? loggerFactory = null)
    {
        _httpClientFactory = httpClientFactory;
        _claudeCode = claudeCode ?? new ClaudeCodeCli(settings?.ClaudeCodeBinaryPath, settings?.ClaudeCodeEnvironment);
        _loggerFactory = loggerFactory;
    }

    /// <summary>
    /// True khi endpoint trỏ về chính máy đang chạy app ⇒ đi thẳng, không qua proxy. Là chỗ DUY NHẤT
    /// định nghĩa "local" cho lời gọi LLM: <see cref="ModelConnectionTester"/> phải trả lời được câu
    /// "lời gọi vừa rồi có đi qua proxy không" để chỉ đúng chỗ hỏng, và nếu nó tự chép lại luật này thì
    /// hai bên sẽ lệch nhau ngay lần đầu ai đó thêm một dạng địa chỉ loopback.
    /// </summary>
    public static bool IsLocalEndpoint(string? endpoint) =>
        endpoint is not null
        && (endpoint.Contains("localhost")
            || endpoint.Contains("127.0.0.1")
            || endpoint.Contains("::1")); // IPv6 loopback, incl. the [::1] URL form

    public IChatClient Create(AiModel model)
    {
        if (ClaudeCodeCli.IsClaudeCodeEndpoint(model.Endpoint))
            return new ClaudeCodeChatClient(model, _claudeCode);

        var http = _httpClientFactory.CreateClient(IsLocalEndpoint(model.Endpoint) ? DirectClientName : ProxiedClientName);

        if (AnthropicVertexChatClient.IsAnthropicVertexEndpoint(model.Endpoint))
            return new AnthropicVertexChatClient(http, model, _loggerFactory);

        var options = new OpenAIClientOptions
        {
            Endpoint = new Uri(model.Endpoint.TrimEnd('/')),
            // Route the SDK through the named HttpClient: it owns the handler pipeline (proxy choice +
            // the per-API request-compatibility shim) and an infinite timeout. LlmClient enforces the single per-call
            // deadline, so disable the SDK's own 100s network timeout here.
            Transport = new HttpClientPipelineTransport(http),
            NetworkTimeout = Timeout.InfiniteTimeSpan,
            // Như mặc định của SDK, trừ ca gateway cắt lời gọi chạy lâu — thử lại ca đó chỉ nhân thời gian chờ.
            RetryPolicy = new LlmRetryPolicy(_loggerFactory?.CreateLogger<LlmRetryPolicy>()),
        };

        var client = new OpenAIClient(new ApiKeyCredential(model.ApiKey), options);
        return client.GetChatClient(model.ModelId).AsIChatClient();
    }
}
