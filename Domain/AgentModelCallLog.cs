namespace ICOGenerator.Domain;

public class AgentModelCallLog
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid ProjectId { get; set; }
    public Project? Project { get; set; }

    public Guid AgentId { get; set; }
    public Agent? Agent { get; set; }

    // Gắn lời gọi với một WorkflowRun để tính chi phí "theo run" ở trang Usage. Nullable: chat BA tương tác
    // và các log cũ (trước khi có cột này) không thuộc run nào nên để trống.
    public Guid? WorkflowRunId { get; set; }

    public string AgentName { get; set; } = string.Empty;
    public string ModelId { get; set; } = string.Empty;

    // Endpoint (URL đã Trim) của bản ghi AiModel phục vụ lời gọi — chụp lại LÚC GỌI để log sống sót khi bản
    // ghi AiModel bị xóa/đổi. Cùng một ModelId có thể khai trên nhiều endpoint (khác giá) nên trang Usage và
    // ModelPriceBook cần cặp (ModelId, Endpoint) mới biết mỗi endpoint tốn bao nhiêu. Rỗng ở log cũ (trước khi
    // có cột này) ⇒ đơn giá lùi về bản AiModel khai trước của ModelId.
    public string Endpoint { get; set; } = string.Empty;

    public string RequestJson { get; set; } = string.Empty;
    public string ResponseText { get; set; } = string.Empty;
    public string? ErrorMessage { get; set; }

    public int PromptTokens { get; set; }

    // Phần của PromptTokens được provider phục vụ từ cache prompt (nằm TRONG PromptTokens, không cộng thêm).
    // 0 khi endpoint không trả prompt_tokens_details.cached_tokens — xem LlmCallResult.CachedPromptTokens.
    public int CachedPromptTokens { get; set; }

    // Phần của PromptTokens provider vừa GHI vào cache prompt ở lời gọi này (Anthropic:
    // cache_creation_input_tokens) — cũng nằm TRONG PromptTokens, tách rời với CachedPromptTokens. 0 khi
    // endpoint không báo con số này (OpenAI không có khái niệm ghi cache tính tiền riêng).
    public int CacheWritePromptTokens { get; set; }

    public int CompletionTokens { get; set; }
    public int TotalTokens { get; set; }

    public long DurationMs { get; set; }

    // Nhịp stream (chỉ lời gọi streaming): ms tới byte đầu tiên, và khoảng lặng dài nhất giữa hai lần nhận dữ
    // liệu. Cả hai null ở lời gọi không stream và ở log cũ; FirstByteMs null mà MaxStreamGapMs có số ⇒ stream
    // không nhận được byte nào (MaxStreamGapMs = cả thời lượng) — xem StreamTiming.
    public long? FirstByteMs { get; set; }
    public long? MaxStreamGapMs { get; set; }

    public int? HttpStatusCode { get; set; }
    public bool IsSuccess { get; set; }

    public int Step { get; set; }
    public string Purpose { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
