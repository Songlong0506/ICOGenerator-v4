using System.Text;
using System.Text.Json;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Domain;
using ICOGenerator.Services.Requirements.Maps;

namespace ICOGenerator.Services.Requirements.Chat;

/// <summary>
/// Kết xuất MỘT lượt hội thoại thành text cho các ngữ cảnh gửi LLM (transcript soạn Product Brief,
/// distill bản đồ bao phủ). Điểm mấu chốt &amp; lý do tồn tại: đính kèm các đáp án gợi ý
/// (<see cref="AgentConversation.Suggestions"/>) của lượt BA ngay sau câu hỏi. Không có chúng, một câu trả
/// lời THAM CHIẾU như "Cả hai mục tiêu trên" / "Tất cả các mục trên" trỏ tới những lựa chọn mà reader chưa
/// từng thấy → mất ngữ cảnh (bản đồ bao phủ không ghi được thông tin, Product Brief hiểu sai).
/// <para>
/// Gom về MỘT chỗ để mọi nơi đọc hội thoại đều nhất quán: trước đây <see cref="ConversationTranscriptBuilder"/>
/// và <see cref="RequirementCoverageService"/> mỗi nơi tự dựng text và cùng bỏ sót suggestions; tách riêng
/// khiến reader thứ N dễ tái lập lại đúng lỗi này. Suggestions chỉ gắn với lượt BA (lượt user không có).
/// </para>
/// </summary>
public static class ConversationTurnRenderer
{
    public static bool IsAssistant(AgentConversation turn) => turn.Role == "assistant";

    /// <summary>
    /// Lượt ⚠️ ĐÓNG một lượt chat đã vỡ (lời gọi LLM lỗi, lượt bị gián đoạn) — nhận ra qua tiền tố dùng
    /// chung <see cref="RequirementScreenText.LlmFailurePrefix"/>. Nó là thông báo của HỆ THỐNG cho người
    /// dùng (tô đỏ + nút "Thử lại"), không phải lời BA nói và không chở mẩu yêu cầu nào.
    /// <para>
    /// MỌI chỗ dựng ngữ cảnh cho model từ hội thoại phải bỏ nó qua phép thử này. Lượt ⚠️ ở lại hội thoại
    /// vĩnh viễn khi người dùng gõ tin mới thay vì bấm "Thử lại"; để nó đi lên thì model đọc "câu trả lời
    /// trước của mình" là một lỗi API, và các bản đúc kết gộp lũy tiến (bản đồ bao phủ, tóm tắt hội
    /// thoại, hồ sơ user) nhận chi tiết lỗi hạ tầng như thể đó là nội dung buổi phỏng vấn. Lọc SAU khi đã
    /// Skip theo con trỏ, không lọc trong truy vấn: các con trỏ gộp đếm trên MỌI dòng hội thoại.
    /// </para>
    /// </summary>
    public static bool IsFailureTurn(AgentConversation turn) =>
        IsAssistant(turn)
        && (turn.Message ?? string.Empty).TrimStart()
            .StartsWith(RequirementScreenText.LlmFailurePrefix, StringComparison.Ordinal);

    /// <summary>
    /// Lượt KHÔNG chở mẩu yêu cầu nào: lượt ⚠️ (<see cref="IsFailureTurn"/>) hoặc một lượt của cặp hỏi–đáp
    /// NGOÀI PHẠM VI (<see cref="AgentConversation.OffTopic"/> — câu hỏi giá vàng và lời từ chối nó). Đây là
    /// phép lọc của mọi tầng ĐÚC KẾT YÊU CẦU từ hội thoại: transcript soạn Brief, bản đồ bao phủ, tóm tắt hội
    /// thoại, hồ sơ user, các bản soạn ngầm, sổ "đã hỏi". Để câu giá vàng lọt vào đó là mời model tìm một
    /// yêu cầu trong nó.
    /// <para>
    /// Ngữ cảnh lượt CHAT thì chỉ lọc lượt ⚠️ (<c>BAChatMessageComposer.AppendTranscript</c>): cặp ngoài phạm vi ở
    /// lại đó để model biết mình đã từ chối gì — xem <see cref="OffTopicExchange"/>.
    /// </para>
    /// </summary>
    public static bool CarriesNoRequirement(AgentConversation turn) => turn.OffTopic || IsFailureTurn(turn);

    /// <summary>
    /// Ghi các lượt CHỞ yêu cầu (bỏ lượt <see cref="CarriesNoRequirement"/>) vào ngữ cảnh gửi model, mỗi lượt một
    /// dòng <c>- {Render}</c>. Đây là khuôn chung của mọi bản soạn ngầm từ hội thoại (bảng luồng, bảng báo cáo,
    /// bảng phân quyền, bản thiết kế UX, mô hình dữ liệu, bản đồ bao phủ, tóm tắt hội thoại) — trước đây mỗi nơi
    /// tự chép vòng lặp này, và một nơi quên phép lọc là lượt ⚠️ lọt lên model.
    /// </summary>
    public static void AppendRequirementTurns(StringBuilder sb, IEnumerable<AgentConversation> turns)
    {
        foreach (var t in turns.Where(t => !CarriesNoRequirement(t)))
            sb.AppendLine($"- {Render(t)}");
    }

    /// <summary>
    /// Nhãn vai + nội dung lượt, và với lượt BA có gợi ý thì kèm danh sách lựa chọn đã đưa ra (đánh số để
    /// câu trả lời tham chiếu "Cả hai"/"Tất cả" nối được về đúng option). KHÔNG kèm bullet/prefix của caller.
    /// </summary>
    public static string Render(AgentConversation turn)
    {
        var isAssistant = IsAssistant(turn);
        var label = isAssistant ? "BA" : "Người dùng";
        var message = (turn.Message ?? string.Empty).Trim();

        if (!isAssistant)
            return $"{label}: {message}";

        var rendered = $"{label}: {message}";

        var suggestions = ParseSuggestions(turn.Suggestions);
        if (suggestions.Count > 0)
        {
            var options = string.Join("; ", suggestions.Select((s, i) => $"[{i + 1}] {s}"));
            rendered += $"\n   (Các lựa chọn gợi ý đã đưa cho người dùng: {options})";
        }

        // Lượt hỏi GỘP: Message chỉ là câu dẫn ngắn, các câu hỏi thật nằm ở cột riêng. Không render thì
        // mọi reader transcript (bản đồ bao phủ, Product Brief, decision log) chỉ thấy câu trả lời mà
        // không biết nó trả lời cho câu hỏi nào — đúng kiểu mất ngữ cảnh mà lớp này sinh ra để chặn.
        var questions = ParseQuestions(turn.Questions);
        if (questions.Count > 0)
        {
            var lines = questions.Select((q, i) =>
            {
                var group = q.Group.Trim();
                var head = $"[{i + 1}] {(group.Length > 0 ? $"{group} — " : "")}{q.Question.Trim()}";
                return q.Suggestions.Count > 0
                    ? $"{head} (gợi ý: {string.Join(" / ", q.Suggestions)})"
                    : head;
            });
            rendered += $"\n   (Các câu hỏi đã đặt trong lượt này: {string.Join("; ", lines)})";
        }

        // BẢNG CỘT BA chốt ở lượt đọc bảng tính nằm ở cột riêng (ColumnMap). Render GỌN — chỉ tên các cột
        // và các cột BA đánh dấu "có dùng" — vì bản đầy đủ (kèm nghĩa từng cột, và mọi chỗ người dùng sửa
        // sau đó) đã đi kèm tài liệu nguồn dưới khối "Bảng cột của … đã CHỐT"; in cả hai là chép đôi một
        // bảng 18 dòng vào mọi ngữ cảnh đọc hội thoại.
        var columnMap = SourceColumnMapBuilder.Parse(turn.ColumnMap);
        if (columnMap.Count > 0)
        {
            var proposed = columnMap.Where(c => c.Used).Select(c => c.Column).ToList();
            var offered = string.Join(", ", columnMap.Select(c => c.Column));
            rendered += $"\n   (Bảng cột BA chốt ở lượt này: {offered}"
                + (proposed.Count > 0 ? $"; DÙNG: {string.Join(", ", proposed)})" : ")");
        }

        return rendered;
    }

    /// <summary>
    /// Giải mã cột <see cref="AgentConversation.Questions"/> (JSON array <see cref="BAChatQuestion"/>)
    /// an toàn như <see cref="ParseSuggestions"/>: null/rỗng/hỏng đều trả mảng rỗng. Câu hỏi rỗng bị bỏ
    /// (không có gì để hỏi).
    /// </summary>
    public static List<BAChatQuestion> ParseQuestions(string? questionsJson)
    {
        if (string.IsNullOrWhiteSpace(questionsJson))
            return new List<BAChatQuestion>();

        try
        {
            var questions = JsonSerializer.Deserialize<List<BAChatQuestion>>(questionsJson) ?? new List<BAChatQuestion>();
            return questions.Where(q => !string.IsNullOrWhiteSpace(q.Question)).ToList();
        }
        catch
        {
            // Dữ liệu cũ/không hợp lệ: bỏ qua, coi như lượt hỏi thường.
            return new List<BAChatQuestion>();
        }
    }

    /// <summary>
    /// Giải mã cột <see cref="AgentConversation.Suggestions"/> (JSON array chuỗi) an toàn: null/rỗng/hỏng
    /// đều trả mảng rỗng. Dùng chung cho cả đường render transcript lẫn <c>BuildAssistantContext</c> (dựng
    /// lại lượt BA cũ đúng JSON để củng cố format) trong <see cref="BAChatService"/>.
    /// </summary>
    public static List<string> ParseSuggestions(string? suggestionsJson)
    {
        if (string.IsNullOrWhiteSpace(suggestionsJson))
            return new List<string>();

        try
        {
            return JsonSerializer.Deserialize<List<string>>(suggestionsJson) ?? new List<string>();
        }
        catch
        {
            // Dữ liệu cũ/không hợp lệ: bỏ qua, coi như không có gợi ý.
            return new List<string>();
        }
    }
}
