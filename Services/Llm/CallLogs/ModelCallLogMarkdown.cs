using ICOGenerator.Localization;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ICOGenerator.Domain;

namespace ICOGenerator.Services.Llm.CallLogs;

/// <summary>Một dòng call log ở dạng đã đọc ra khỏi DB, đủ để dựng bản Markdown xuất ra.</summary>
public sealed record ModelCallLogExportItem(
    Guid Id, DateTime CreatedAtUtc, string AgentName, string ModelId, string Purpose, int Step,
    string RequestJson, string ResponseText, string? ErrorMessage,
    int PromptTokens, int CachedPromptTokens, int CacheWritePromptTokens, int CompletionTokens, int TotalTokens,
    long DurationMs, int? HttpStatusCode, bool IsSuccess, Guid? WorkflowRunId,
    long? FirstByteMs = null, long? MaxStreamGapMs = null)
{
    public static ModelCallLogExportItem From(AgentModelCallLog log) => new(
        log.Id, log.CreatedAt, log.AgentName, log.ModelId, log.Purpose, log.Step,
        log.RequestJson, log.ResponseText, log.ErrorMessage,
        log.PromptTokens, log.CachedPromptTokens, log.CacheWritePromptTokens, log.CompletionTokens, log.TotalTokens,
        log.DurationMs, log.HttpStatusCode, log.IsSuccess, log.WorkflowRunId,
        log.FirstByteMs, log.MaxStreamGapMs);
}

/// <summary>
/// Dựng file Markdown "mang một lời gọi model đi hỏi chỗ khác": người dùng thấy response không như ý thì
/// tải trọn ngữ cảnh của lượt gọi đó ra một file để dán cho một AI khác soi.
///
/// <para>
/// Vì sao là Markdown chứ không phải chính <c>RequestJson</c>: thứ cần đọc nằm trong <c>messages</c>, mà ở
/// dạng JSON thì mọi xuống dòng của prompt là <c>\n</c> và mọi dấu nháy bị escape — người lẫn model đều
/// phải giải mã trước khi đọc được câu đầu tiên. Ở đây mỗi message là một khối riêng có ghi rõ VAI và ĐỘ
/// DÀI, nên câu hỏi "sai vì prompt hay vì context" nhìn thấy được ngay từ mục lục.
/// </para>
///
/// <para>
/// Bản xuất KHÔNG cắt bớt nội dung. Cắt một khối context ở giữa là bỏ đi đúng thứ đang cần soi, và người
/// đọc file không có cách nào biết phần mất là phần nào. Cỡ file được chặn ở tầng trên bằng SỐ lời gọi
/// trong cụm (xem <c>ExportCallLogTurnQuery</c>), không phải bằng kéo cắt ở đây.
/// </para>
///
/// <para>
/// Ảnh gửi kèm chỉ được NÊU TÊN, giống <see cref="ModelCallRequestPreview"/>: bytes nằm trên đĩa
/// (<see cref="ModelCallImageStore"/>), nhúng base64 vào đây thì một file .md phồng lên hàng megabyte chữ
/// rác mà không ai đọc được.
/// </para>
/// </summary>
public static class ModelCallLogMarkdown
{
    /// <summary>Khối mở đầu: nói thẳng cho người/AI đọc file biết phải trả lời câu hỏi gì.</summary>
    private static string ReadingGuide => Loc.T("ModelCallLogMarkdown.ReadingGuide");

    /// <summary>Bản Markdown của MỘT lời gọi.</summary>
    public static string Render(ModelCallLogExportItem item)
    {
        var sb = new StringBuilder();
        sb.Append("# AI Call Log — ").Append(Label(item)).AppendLine();
        sb.AppendLine();
        sb.AppendLine(ReadingGuide);
        sb.AppendLine();
        AppendCall(sb, item, heading: 2, index: null);
        return sb.ToString();
    }

    /// <summary>
    /// Bản Markdown của một CỤM lời gọi (các lượt gọi cùng thuộc một lượt làm việc). Lời gọi neo — dòng
    /// người dùng bấm tải — được đánh dấu để người đọc biết bắt đầu từ đâu.
    /// </summary>
    public static string Render(IReadOnlyList<ModelCallLogExportItem> items, Guid anchorId, string groupingNote)
    {
        if (items.Count == 1)
            return Render(items[0]);

        var sb = new StringBuilder();
        sb.Append(Loc.T("ModelCallLogMarkdown.Render")).Append(items.Count).Append(Loc.T("ModelCallLogMarkdown.Render.2")).AppendLine();
        sb.AppendLine();
        sb.AppendLine(ReadingGuide);
        sb.AppendLine(">");
        sb.AppendLine(Loc.T("ModelCallLogMarkdown.Render.3"));
        sb.AppendLine(Loc.T("ModelCallLogMarkdown.Render.4"));
        sb.AppendLine(Loc.T("ModelCallLogMarkdown.Render.5"));
        sb.AppendLine();
        sb.AppendLine(Loc.T("ModelCallLogMarkdown.Render.6"));
        sb.AppendLine();
        sb.AppendLine(Loc.T("ModelCallLogMarkdown.Render.7"));
        sb.AppendLine("|---|---|---|---|---|---|");
        for (var i = 0; i < items.Count; i++)
        {
            var x = items[i];
            var mark = x.Id == anchorId ? Loc.T("ModelCallLogMarkdown.Render.8") : string.Empty;
            sb.Append("| ").Append(i + 1)
                .Append(" | ").Append(Escape(Label(x))).Append(mark)
                .Append(" | ").Append(Timestamp(x.CreatedAtUtc))
                .Append(" | ").Append(x.DurationMs).Append(" ms")
                .Append(" | ").Append(x.TotalTokens.ToString("N0", CultureInfo.InvariantCulture))
                .Append(" | ").Append(Status(x))
                .AppendLine(" |");
        }

        sb.AppendLine();
        sb.AppendLine(Loc.T("ModelCallLogMarkdown.Render.9", groupingNote));
        sb.AppendLine();

        for (var i = 0; i < items.Count; i++)
            AppendCall(sb, items[i], heading: 2, index: i + 1, isAnchor: items[i].Id == anchorId);

        return sb.ToString();
    }

    /// <summary>Tên file tải về: đọc được bằng mắt và sắp xếp được theo thời gian.</summary>
    public static string FileName(ModelCallLogExportItem item, bool cluster)
    {
        var prefix = cluster ? "call-log-cum" : "call-log";
        var purpose = Slug(item.Purpose);
        var stamp = item.CreatedAtUtc.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        return $"{prefix}-{purpose}-{stamp}.md";
    }

    private static void AppendCall(StringBuilder sb, ModelCallLogExportItem item, int heading, int? index, bool isAnchor = false)
    {
        var h = new string('#', heading);
        sb.Append(h).Append(' ');
        if (index is { } n)
            sb.Append(n).Append(". ");
        sb.Append(Label(item)).Append(" — ").Append(Timestamp(item.CreatedAtUtc));
        if (isAnchor)
            sb.Append(Loc.T("ModelCallLogMarkdown.AppendCall"));
        sb.AppendLine();
        sb.AppendLine();

        AppendMetadata(sb, item, heading + 1);
        AppendRequest(sb, item, heading + 1);
        AppendBlock(sb, heading + 1, "Response", item.ResponseText,
            empty: Loc.T("ModelCallLogMarkdown.AppendCall.2"));

        // Khối lỗi chỉ hiện khi có lỗi thật: in một mục "Lỗi: (không có)" vào mọi bản xuất là dạy người đọc
        // lướt qua đúng cái mục quan trọng nhất khi nó có nội dung.
        if (!string.IsNullOrWhiteSpace(item.ErrorMessage))
            AppendBlock(sb, heading + 1, Loc.T("ModelCallLogMarkdown.AppendCall.3"), item.ErrorMessage!, empty: string.Empty);
    }

    private static void AppendMetadata(StringBuilder sb, ModelCallLogExportItem item, int heading)
    {
        var request = Parse(item.RequestJson);

        sb.Append(new string('#', heading)).AppendLine(Loc.T("ModelCallLogMarkdown.AppendMetadata"));
        sb.AppendLine();
        sb.AppendLine(Loc.T("ModelCallLogMarkdown.AppendMetadata.2"));
        sb.AppendLine("|---|---|");
        Row(sb, "Log id", item.Id.ToString());
        Row(sb, "Agent", item.AgentName);
        Row(sb, "Model", item.ModelId);
        Row(sb, "Purpose", item.Purpose);
        if (item.Step > 1)
            Row(sb, "Step", item.Step.ToString(CultureInfo.InvariantCulture));
        Row(sb, Loc.T("ModelCallLogMarkdown.AppendMetadata.3"), Timestamp(item.CreatedAtUtc));
        Row(sb, Loc.T("ModelCallLogMarkdown.AppendMetadata.4"), Status(item));
        Row(sb, Loc.T("ModelCallLogMarkdown.AppendMetadata.5"), item.DurationMs + " ms");
        if (StreamTimingText(item) is { } streamTiming)
            Row(sb, Loc.T("ModelCallLogMarkdown.StreamTiming"), streamTiming);
        Row(sb, "Token", Tokens(item));
        Row(sb, "Workflow run", item.WorkflowRunId?.ToString() ?? Loc.T("ModelCallLogMarkdown.AppendMetadata.6"));

        // Các tham số THẬT SỰ đã đi ra, đọc lại từ chính RequestJson: response_format là thứ endpoint hay từ
        // chối, còn stream quyết định lời gọi có đi đường SSE hay không. App không còn gửi temperature, nhưng
        // log cũ trong DB vẫn có trường này nên vẫn đọc ra nếu có.
        foreach (var (label, key) in ParameterKeys)
        {
            if (request?[key] is { } value)
                Row(sb, label, Inline(value));
        }

        if (request?["_approxBodyBytes"]?.GetValue<long>() is { } bytes)
            Row(sb, Loc.T("ModelCallLogMarkdown.AppendMetadata.7"), Bytes(bytes));

        sb.AppendLine();
    }

    private static readonly (string Label, string Key)[] ParameterKeys =
    {
        ("temperature", "temperature"),
        ("max_tokens", "max_tokens"),
        ("max_completion_tokens", "max_completion_tokens"),
        ("stream", "stream"),
        ("response_format", "response_format"),
        ("tools", "tools"),
        ("thinking", "thinking"),
        ("prompt_cache_key", "prompt_cache_key"),
        ("prompt_cache_retention", "prompt_cache_retention"),
    };

    private static void AppendRequest(StringBuilder sb, ModelCallLogExportItem item, int heading)
    {
        var request = Parse(item.RequestJson);
        var messages = request?["messages"] as JsonArray;

        // RequestJson hỏng/khuyết (log rất cũ, hoặc lời gọi chết trước khi dựng được preview): đổ nguyên
        // chuỗi ra chứ KHÔNG bỏ mục — bản xuất mà thiếu hẳn phần request thì vô dụng đúng lúc cần nhất.
        if (messages == null)
        {
            AppendBlock(sb, heading, Loc.T("ModelCallLogMarkdown.AppendRequest"),
                item.RequestJson, empty: Loc.T("ModelCallLogMarkdown.AppendRequest.2"));
            return;
        }

        sb.Append(new string('#', heading)).Append(" Request — ").Append(messages.Count).AppendLine(" message");
        sb.AppendLine();

        for (var i = 0; i < messages.Count; i++)
        {
            var message = messages[i];
            var role = message?["role"]?.GetValue<string>() ?? "?";
            var content = message?["content"];

            if (content is JsonValue value && value.TryGetValue<string>(out var text))
            {
                AppendMessage(sb, heading + 1, i + 1, role, text.Length + Loc.T("ModelCallLogMarkdown.AppendRequest.3"));
                AppendFenced(sb, text);
                continue;
            }

            if (content is JsonArray parts)
            {
                AppendMessage(sb, heading + 1, i + 1, role, parts.Count + Loc.T("ModelCallLogMarkdown.AppendRequest.4"));
                foreach (var part in parts)
                    AppendPart(sb, part);
                continue;
            }

            AppendMessage(sb, heading + 1, i + 1, role, Loc.T("ModelCallLogMarkdown.AppendRequest.5"));
        }
    }

    private static void AppendMessage(StringBuilder sb, int heading, int index, string role, string note)
    {
        sb.Append(new string('#', heading)).Append(" [").Append(index).Append("] ").Append(role)
            .Append(" — ").Append(note).AppendLine();
        sb.AppendLine();
    }

    /// <summary>
    /// Một phần nội dung của message nhiều part. Part chữ đi ra dạng khối code như message thường; các part
    /// còn lại (ảnh/file/uri) chỉ có phần MÔ TẢ trong log nên ở đây cũng chỉ là một dòng liệt kê — kèm câu
    /// nói rõ bytes không nằm trong file, để người đọc không đi tìm một thứ chưa từng được xuất ra.
    /// </summary>
    private static void AppendPart(StringBuilder sb, JsonNode? part)
    {
        var type = part?["type"]?.GetValue<string>();
        if (type == "text")
        {
            AppendFenced(sb, part?["text"]?.GetValue<string>() ?? string.Empty);
            return;
        }

        var name = part?["name"]?.GetValue<string>();
        var mediaType = part?["mediaType"]?.GetValue<string>();
        var bytes = part?["bytes"]?.GetValue<long>();
        var index = part?["index"]?.GetValue<int>();

        sb.Append("- **").Append(type ?? "?").Append("**");
        if (index is { } n) sb.Append(" #").Append(n);
        if (!string.IsNullOrWhiteSpace(name)) sb.Append(" · ").Append(Escape(name!));
        if (!string.IsNullOrWhiteSpace(mediaType)) sb.Append(" · ").Append(mediaType);
        if (bytes is { } size) sb.Append(" · ").Append(Bytes(size));
        sb.AppendLine(Loc.T("ModelCallLogMarkdown.AppendPart"));
        sb.AppendLine();
    }

    private static void AppendBlock(StringBuilder sb, int heading, string title, string body, string empty)
    {
        sb.Append(new string('#', heading)).Append(' ').AppendLine(title);
        sb.AppendLine();
        if (string.IsNullOrEmpty(body))
        {
            if (empty.Length > 0)
            {
                sb.AppendLine(empty);
                sb.AppendLine();
            }
            return;
        }
        AppendFenced(sb, body);
    }

    /// <summary>
    /// Khối code bao quanh nội dung. Rào code dài hơn chuỗi backtick DÀI NHẤT bên trong: prompt của repo này
    /// là file Markdown có sẵn khối ```json bên trong, rào ba backtick cứng sẽ bị chính nội dung đóng sớm và
    /// nửa sau của prompt tràn ra ngoài dưới dạng Markdown đã render — đúng chỗ người đọc cần đọc nguyên văn.
    /// </summary>
    private static void AppendFenced(StringBuilder sb, string content)
    {
        var fence = new string('`', FenceLength(content));
        sb.Append(fence).AppendLine("text");
        sb.AppendLine(content.TrimEnd('\n', '\r'));
        sb.AppendLine(fence);
        sb.AppendLine();
    }

    internal static int FenceLength(string content)
    {
        var longest = 0;
        var run = 0;
        foreach (var c in content)
        {
            run = c == '`' ? run + 1 : 0;
            if (run > longest) longest = run;
        }
        return Math.Max(3, longest + 1);
    }

    private static JsonObject? Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void Row(StringBuilder sb, string label, string value) =>
        sb.Append("| ").Append(label).Append(" | ").Append(Escape(value)).AppendLine(" |");

    private static string Label(ModelCallLogExportItem item) =>
        string.IsNullOrWhiteSpace(item.Purpose) ? item.AgentName : item.Purpose;

    // Nhịp stream — xem StreamTiming. Không có số đo (lời gọi không stream, log cũ) ⇒ không in dòng nào.
    private static string? StreamTimingText(ModelCallLogExportItem item) => (item.FirstByteMs, item.MaxStreamGapMs) switch
    {
        ({ } first, { } gap) => Loc.T("ModelCallLogMarkdown.StreamTiming.Value", first, gap),
        (null, { } whole) => Loc.T("ModelCallLogMarkdown.StreamTiming.NoByte", whole),
        _ => null,
    };

    private static string Status(ModelCallLogExportItem item)
    {
        var status = item.IsSuccess ? "Success" : "Error";
        return item.HttpStatusCode is { } code ? $"{status} (HTTP {code})" : status;
    }

    private static string Tokens(ModelCallLogExportItem item)
    {
        var sb = new StringBuilder();
        sb.Append(Loc.T("ModelCallLogMarkdown.Tokens")).Append(item.TotalTokens.ToString("N0", CultureInfo.InvariantCulture));
        sb.Append(" · prompt ").Append(item.PromptTokens.ToString("N0", CultureInfo.InvariantCulture));
        // Phần đọc/ghi cache nằm TRONG prompt chứ không cộng thêm (xem AgentModelCallLog.CachedPromptTokens,
        // CacheWritePromptTokens) — nói rõ ở đây vì người đọc bản xuất không có chú thích của cột DB bên cạnh.
        var cacheParts = new List<string>();
        if (item.CachedPromptTokens > 0)
            cacheParts.Add(item.CachedPromptTokens.ToString("N0", CultureInfo.InvariantCulture) + Loc.T("ModelCallLogMarkdown.Tokens.3"));
        if (item.CacheWritePromptTokens > 0)
            cacheParts.Add(item.CacheWritePromptTokens.ToString("N0", CultureInfo.InvariantCulture) + Loc.T("ModelCallLogMarkdown.Tokens.4"));
        if (cacheParts.Count > 0)
            sb.Append(Loc.T("ModelCallLogMarkdown.Tokens.2")).Append(string.Join(", ", cacheParts)).Append(')');
        sb.Append(" · completion ").Append(item.CompletionTokens.ToString("N0", CultureInfo.InvariantCulture));
        return sb.ToString();
    }

    private static string Timestamp(DateTime utc) =>
        utc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC";

    private static string Bytes(long bytes) => bytes switch
    {
        < 1024 => bytes + " B",
        < 1024 * 1024 => (bytes / 1024d).ToString("N1", CultureInfo.InvariantCulture) + " KB",
        _ => (bytes / (1024d * 1024d)).ToString("N1", CultureInfo.InvariantCulture) + " MB",
    };

    // Một instance dùng chung: JsonSerializerOptions mới cho MỖI node là dựng lại cache metadata mỗi lần.
    private static readonly JsonSerializerOptions InlineJson = new() { WriteIndented = false };

    private static string Inline(JsonNode value) => value.ToJsonString(InlineJson);

    /// <summary>Giá trị đi vào một Ô BẢNG Markdown: '|' không escape sẽ cắt hàng thành nhiều cột.</summary>
    private static string Escape(string value) =>
        value.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");

    /// <summary>Phần tên file lấy từ dữ liệu: chỉ giữ chữ/số/gạch để không đụng luật đặt tên của OS nào.</summary>
    private static string Slug(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (char.IsAsciiLetterOrDigit(c)) sb.Append(c);
            else if (c is '-' or '_' or ' ') sb.Append('-');
        }
        var slug = sb.ToString().Trim('-');
        return slug.Length == 0 ? "call" : slug;
    }
}
