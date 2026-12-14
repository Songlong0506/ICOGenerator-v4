using ICOGenerator.Localization;
using System.Text.Encodings.Web;
using System.Text.Json;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Llm;
using ICOGenerator.Services.Prompts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using ICOGenerator.Services.Learning;
using ICOGenerator.Services.Requirements.Coverage;
using ICOGenerator.Services.Requirements.Documents;
using ICOGenerator.Services.Requirements.Gates;
using ICOGenerator.Services.Requirements.Interview;
using ICOGenerator.Services.Requirements.Maps;
using ICOGenerator.Services.Requirements.Sources;
using ICOGenerator.Services.Requirements.Ux;
using ICOGenerator.Services.Llm.CallLogs;
using ICOGenerator.Services.Llm.Providers;

namespace ICOGenerator.Services.Requirements.Chat;

/// <summary>
/// Lắp danh sách message gửi model cho MỘT lượt chat của <see cref="BAChatService"/>: system prompt (phỏng vấn
/// hoặc yêu cầu thay đổi), bối cảnh tổ chức, ghi chú checklist, các bảng đã chốt và transcript. Chỉ đọc
/// <see cref="BAChatTurnContext"/> đã chốt ở đầu lượt — không tự tra thêm dữ liệu dự án.
/// </summary>
internal sealed class BAChatMessageComposer
{
    private readonly PromptTemplateService _promptTemplateService;
    private readonly OrganizationContextService _orgContext;
    private readonly ChecklistNoteStore _checklistNotes;

    public BAChatMessageComposer(
        PromptTemplateService promptTemplateService,
        OrganizationContextService orgContext,
        ChecklistNoteStore checklistNotes)
    {
        _promptTemplateService = promptTemplateService;
        _orgContext = orgContext;
        _checklistNotes = checklistNotes;
    }

    /// <summary>
    /// Lắp ngữ cảnh của lượt thành danh sách message gửi model. Nội dung từng khối nằm ở
    /// <see cref="BAChatPromptBlocks"/>; ở đây chỉ có THỨ TỰ và điều kiện đính — và thứ tự là một phần của
    /// hành vi, xem ghi chú prompt cache ngay dưới.
    /// </summary>
    internal async Task<List<ChatMessage>> BuildMessagesAsync(BAChatTurnContext turn, Agent ba, CancellationToken cancellationToken)
    {
        if (turn.ChangeMode)
            return await BuildChangeRequestMessagesAsync(turn, cancellationToken);

        var project = turn.Project;
        // ĐIỂM CACHE (PromptCacheHint) đánh dấu chỗ kết thúc các đoạn prefix tĩnh: prompt nền, rồi hết các
        // khối "thỉnh thoảng mới đổi" (nguồn/tổ chức/checklist/hồ sơ), rồi bộ nhớ hội thoại. OpenAI không
        // cần dấu (tự cache theo prefix); Anthropic chỉ cache đúng ở chỗ được xin — xem AnthropicVertexChatClient.
        var messages = new List<ChatMessage>
        {
            new ChatMessage(ChatRole.System, _promptTemplateService.Get("BusinessAnalyst/requirement-chat.v4.md")).AsCacheBreakpoint()
        };

        // TEXT TÀI LIỆU NGUỒN ĐẶT NGAY ĐÂY, KHÔNG PHẢI Ở LƯỢT USER CUỐI — đây là một quyết định về CHI PHÍ,
        // không phải về cách trình bày. Prompt cache của OpenAI khớp theo PREFIX: mọi thứ đứng trước khối
        // đầu tiên thay đổi trong lượt này đều được phục vụ từ cache với giá rẻ hơn 10 lần. Text nguồn là
        // khối LỚN (tới 20.000 ký tự mỗi file) và TĨNH (không đổi cho tới khi người dùng upload thêm), mà
        // trước đây nó bị đính vào lượt user CUỐI CÙNG — vị trí biến động nhất trong cả danh sách — nên
        // lượt nào cũng trả giá đầy đủ cho đúng những byte không hề đổi.
        //
        // Không mất mát gì ở trạng thái ổn định — ảnh chỉ đi kèm cho tới khi BA ghi xong VisionSummary,
        // sau đó mọi lượt đều là lượt không ảnh (xem SourceContextBuilder).
        if (turn.SourceTextInPrefix)
            messages.Add(new ChatMessage(ChatRole.System, turn.SourceContents.TextOnly()));

        // Bối cảnh tổ chức Bosch render từ dữ liệu HR thật (OrgUnits/Associates, có cache) + đơn vị yêu cầu
        // của dự án (nếu đã gắn lúc tạo project): BA hiểu ngay tên phòng ban/chức danh người dùng nhắc tới,
        // gợi ý bằng tên phòng thật và hỏi luồng duyệt đúng ngôn ngữ manager/HoD. Fail-open: chưa có dữ
        // liệu ⇒ bỏ qua, chat như cũ. Xem OrganizationContextService.
        var organizationContext = await _orgContext.BuildCombinedContextAsync(project.OrgUnitCode, cancellationToken);
        if (!string.IsNullOrWhiteSpace(organizationContext))
            messages.Add(new ChatMessage(ChatRole.System, organizationContext));

        var checklistBucket = await _checklistNotes.ResolveBucketAsync(project.OrgUnitCode, cancellationToken);
        var learnedChecklist = await _checklistNotes.BuildForChatAsync(ba, checklistBucket, cancellationToken);
        if (!string.IsNullOrWhiteSpace(learnedChecklist))
            messages.Add(new ChatMessage(ChatRole.System, BAChatPromptBlocks.LearnedChecklist(learnedChecklist)));

        if (!string.IsNullOrWhiteSpace(turn.UserMemory))
            messages.Add(new ChatMessage(ChatRole.System, BAChatPromptBlocks.UserProfile(turn.UserMemory)));
        messages[^1].AsCacheBreakpoint();

        if (!string.IsNullOrWhiteSpace(turn.Memory.Summary))
            messages.Add(new ChatMessage(ChatRole.System, BAChatPromptBlocks.ConversationMemory(turn.Memory.Summary)).AsCacheBreakpoint());

        // Danh sách câu hỏi lấy từ CHÍNH lượt gộp vừa chạy, không đọc lại project.OpenQuestions: lượt gộp
        // có thể chạy trong một DI scope riêng (PrepareTurnContextAsync), nên entity ở đây chưa thấy nó.
        var openQuestions = turn.CoverageUpdate.Questions;

        if (!string.IsNullOrWhiteSpace(turn.CoverageUpdate.Map))
            messages.Add(new ChatMessage(ChatRole.System, BAChatPromptBlocks.CoverageMap(turn.CoverageUpdate.Map)));

        if (openQuestions.Any(q => q.IsOpen))
            messages.Add(new ChatMessage(ChatRole.System, BAChatPromptBlocks.OpenQuestions(openQuestions)));

        AppendTableBlocks(messages, turn);
        AppendInterviewClosing(messages, turn);

        // KHÔNG còn khối "## Các câu hỏi BẠN ĐÃ HỎI ở những lượt trước" ở đây. Nó từng liệt kê lại các
        // câu cũ ngay trước transcript, nhưng danh sách ấy dựng từ CHÍNH `turn.Recent` — đúng cái list mà
        // AppendTranscript ngay dưới gửi nguyên văn — nên nó là một bản chép đôi trọn vẹn, không bao giờ
        // chở thêm được một câu nào (AskedQuestionHistory.Collect đọc `Message` và cột `Questions`, mà
        // BuildAssistantContext echo lại cả hai). Đo trên log BAChat 2026-09-05: 16 dòng của khối ↔ đúng
        // 16 lượt assistant của transcript, ~5.000 ký tự trả tiền hai lần mỗi lượt — và trả GIÁ ĐẦY ĐỦ,
        // vì khối này đổi sau mỗi lượt nên nằm ngoài prefix cache.
        //
        // Thứ giữ cho việc bỏ này an toàn là encoder ở BuildAssistantContext: transcript chỉ thay thế
        // được khối kia khi model ĐỌC được nó. Chừng nào lượt assistant còn đi lên dưới dạng
        // "C\u1EA3m \u01A1n…" thì câu hỏi cũ coi như không có mặt. Hai thay đổi đó là một cặp.
        //
        // Phanh TẤT ĐỊNH không đụng tới: ApplyRepeatedQuestionBrake vẫn đọc `turn.AskedBefore` và vẫn
        // loại câu trùng khỏi lượt trả lời.
        AppendTranscript(messages, turn);
        return messages;
    }

    /// <summary>
    /// Ngữ cảnh của lượt ở chế độ YÊU CẦU THAY ĐỔI (<see cref="RequirementChangeMode"/>): prompt riêng gọn
    /// hơn nhiều, bản Brief ĐÃ DUYỆT thay cho bản đồ bao phủ + bốn bảng đã chốt, bối cảnh tổ chức rút gọn,
    /// mục lục màn hình thay cho phạm vi màn hình đầy đủ, và chỉ các lượt sau mốc duyệt đi nguyên văn
    /// (phần trước đã được gộp vào tóm tắt — xem <c>BAChatService.BuildTurnContextAsync</c>).
    ///
    /// <para>
    /// Bỏ hẳn: bản đồ bao phủ, bảng luồng/báo cáo/phân quyền/thông báo, checklist học được, khối "CHẶNG VỀ
    /// ĐÍCH". Luật "không hỏi phân quyền / thông báo / giao diện" mà các khối bảng chở nay nằm trong chính
    /// prompt <c>requirement-change.v1.md</c>. Thứ tự vẫn theo độ biến động tăng dần (prompt cache).
    /// </para>
    /// </summary>
    private async Task<List<ChatMessage>> BuildChangeRequestMessagesAsync(BAChatTurnContext turn, CancellationToken cancellationToken)
    {
        var project = turn.Project;
        var messages = new List<ChatMessage>
        {
            new ChatMessage(ChatRole.System, _promptTemplateService.Get(BAChatService.ChangeRequestPromptKey)).AsCacheBreakpoint()
        };

        var organizationContext = await _orgContext.BuildChangeRequestContextAsync(project.OrgUnitCode, cancellationToken);
        if (!string.IsNullOrWhiteSpace(organizationContext))
            messages.Add(new ChatMessage(ChatRole.System, organizationContext));

        if (!string.IsNullOrWhiteSpace(turn.UserMemory))
            messages.Add(new ChatMessage(ChatRole.System, BAChatPromptBlocks.UserProfile(turn.UserMemory)));

        var brief = turn.ApprovedBrief!;
        messages.Add(new ChatMessage(ChatRole.System, BAChatPromptBlocks.ApprovedBrief(brief.VersionName, brief.Content)).AsCacheBreakpoint());

        if (turn.SourceTextInPrefix)
            messages.Add(new ChatMessage(ChatRole.System, turn.SourceContents.TextOnly()));

        if (!string.IsNullOrWhiteSpace(turn.Memory.Summary))
            messages.Add(new ChatMessage(ChatRole.System, BAChatPromptBlocks.ConversationMemory(turn.Memory.Summary)));
        messages[^1].AsCacheBreakpoint();

        var screenIndex = UxBlueprintRenderer.RenderScreenIndex(project.UxBlueprint);
        if (!string.IsNullOrWhiteSpace(screenIndex))
            messages.Add(new ChatMessage(ChatRole.System, BAChatPromptBlocks.ScreenIndex(screenIndex)));

        var openQuestions = turn.CoverageUpdate.Questions;
        if (openQuestions.Any(q => q.IsOpen))
            messages.Add(new ChatMessage(ChatRole.System, BAChatPromptBlocks.OpenQuestions(openQuestions)));

        AppendTranscript(messages, turn);
        return messages;
    }

    /// <summary>
    /// Các khối bảng ĐÃ CÓ (luồng, thiết kế màn hình, báo cáo, phân quyền) cùng các lệnh hoãn đi kèm. Không
    /// bảng nào được BÀY ra trong khung chat: cả bốn do BA soạn ngầm (bảng báo cáo giữa buổi, ba bảng còn lại
    /// ở bước "Write Requirement"), nên ở đây chúng chỉ là NGỮ CẢNH cho lượt chat.
    ///
    /// <para>
    /// Vị trí đính là một quyết định về CHI PHÍ: các khối này nằm ở vùng biến động của danh sách message, SAU
    /// khối tài liệu nguồn tĩnh, nên prefix cache không mất gì (xem ghi chú prompt cache ở
    /// <see cref="BuildMessagesAsync"/>).
    /// </para>
    /// </summary>
    private static void AppendTableBlocks(List<ChatMessage> messages, BAChatTurnContext turn)
    {
        var project = turn.Project;

        AppendKnownTable(messages, FlowMapBuilder.RenderBlock(project.FlowMap), BAChatPromptBlocks.DraftedFlowMap);
        AppendKnownTable(messages, UxBlueprintRenderer.RenderChatBlock(project.UxBlueprint), BAChatPromptBlocks.ConfirmedUxBlueprint);
        AppendKnownTable(messages, ReportMapBuilder.RenderConfirmedBlock(project.ReportMap), BAChatPromptBlocks.ConfirmedReportMap);

        // PHÂN QUYỀN — hai trạng thái, hai lệnh khác nhau, và lệnh nào cũng do CƠ CHẾ chọn chứ không để model
        // tự đoán: đã có bảng (BA soạn ở bước "Write Requirement", người dùng sửa được ở popup) / chưa (cấm hỏi lẻ).
        var confirmedMatrix = PermissionMatrixBuilder.RenderConfirmedBlock(project.PermissionMatrix);
        if (!string.IsNullOrWhiteSpace(confirmedMatrix))
            messages.Add(new ChatMessage(ChatRole.System, BAChatPromptBlocks.ConfirmedPermissionMatrix(confirmedMatrix)));
        else
            messages.Add(new ChatMessage(ChatRole.System, BAChatPromptBlocks.PermissionMatrixDeferred));

        // THÔNG BÁO / NHẮC NHỞ — lệnh KHÔNG HỎI vô điều kiện. Lệnh này không cần đường thoát nào: nhóm không
        // bao giờ chặn cổng readiness (CoverageUnaskedGroupGuard đặt nó về trạng thái không chặn ở mọi lượt
        // distill), nên cấm hỏi không khóa chết được nút "Write Requirement".
        messages.Add(new ChatMessage(ChatRole.System, BAChatPromptBlocks.NotificationDeferred));
    }

    /// <summary>
    /// Đính khối "## CHẶNG VỀ ĐÍCH" khi buổi phỏng vấn đã quá ngân sách lượt mà bản đồ còn nhóm hở phải
    /// đóng bằng câu hỏi. Hai điều kiện, thiếu một là không đính:
    ///
    /// <list type="bullet">
    ///   <item>đã quá ngân sách (<see cref="InterviewPaceBudget.IsClosing"/>);</item>
    ///   <item>còn ít nhất một nhóm hở được phép hỏi — hết rồi thì một khối giục "đóng các nhóm còn hở" với
    ///   danh sách rỗng chỉ đẩy model sang hỏi lẻ đúng nhóm nó bị cấm hỏi.</item>
    /// </list>
    ///
    /// Đứng SAU các khối bảng: nó thuộc vùng biến động của danh sách message (đổi theo số lượt), nên không
    /// đụng tới prefix cache — xem ghi chú ở <see cref="BuildMessagesAsync"/>.
    /// </summary>
    private static void AppendInterviewClosing(List<ChatMessage> messages, BAChatTurnContext turn)
    {
        if (!InterviewPaceBudget.IsClosing(turn.UserTurnCount))
            return;

        var groups = InterviewPaceBudget.GroupsToClose(turn.Project.RequirementCoverageMap);
        if (groups.Count == 0)
            return;

        messages.Add(new ChatMessage(ChatRole.System, BAChatPromptBlocks.InterviewClosing(turn.UserTurnCount, groups)));
    }

    /// <summary>
    /// Các lượt hội thoại gần đây, dựng lại đúng hình dạng model được yêu cầu xuất (xem
    /// <see cref="BuildAssistantContext"/>). Tài liệu nguồn đi kèm ĐÚNG lượt user cuối, và chỉ khi phần
    /// text của chúng chưa được tách lên đầu prompt.
    /// </summary>
    private static void AppendTranscript(List<ChatMessage> messages, BAChatTurnContext turn)
    {
        var recent = turn.Recent;
        for (var i = 0; i < recent.Count; i++)
        {
            var c = recent[i];
            // Lượt ⚠️ đóng một lượt đã vỡ KHÔNG đi lên model: nó không phải lời BA, và echo lại nó dưới
            // dạng {message: "⚠️ …"} là dạy model rằng lượt trước của nó là một lỗi API — xem
            // ConversationTurnRenderer.IsFailureTurn. Bỏ qua bằng `continue` nên chỉ số `i` của các lượt
            // còn lại (LastUserIndex) không xê dịch.
            if (ConversationTurnRenderer.IsFailureTurn(c))
                continue;

            var isAssistant = c.Role == "assistant";
            // Lượt cũ của BA được "dựng lại" đúng JSON {message, suggestions}. Nếu chỉ đưa text thuần,
            // model thấy phản hồi trước của mình là văn xuôi và bắt chước → bỏ JSON từ lượt 2 trở đi,
            // mất luôn gợi ý. Đưa lại đúng format giúp model giữ JSON ở mọi lượt.
            var text = isAssistant ? BuildAssistantContext(c) : c.Message;

            // SourceTextInPrefix ⇒ khối nguồn đã đi ở đầu prompt rồi, đính lại đây là chép đôi.
            if (!isAssistant && i == turn.LastUserIndex && turn.SourceContents.Count > 0 && !turn.SourceTextInPrefix)
            {
                var contents = new List<AIContent> { new TextContent(text) };
                contents.AddRange(turn.SourceContents.Contents);
                messages.Add(new ChatMessage(ChatRole.User, contents));
            }
            else
            {
                messages.Add(new ChatMessage(isAssistant ? ChatRole.Assistant : ChatRole.User, text));
            }
        }
    }

    /// <summary>
    /// Đính một khối bảng ĐÃ CÓ vào ngữ cảnh lượt chat, sau dòng tiêu đề + câu lệnh của nó. Bảng chưa có
    /// (<paramref name="block"/> null/rỗng) ⇒ không đính gì.
    /// </summary>
    private static void AppendKnownTable(List<ChatMessage> messages, string? block, string instruction)
    {
        if (string.IsNullOrWhiteSpace(block))
            return;

        messages.Add(new ChatMessage(ChatRole.System, instruction + "\n" + block));
    }

    // Encoder GIỮ NGUYÊN chữ có dấu — không phải chuyện thẩm mỹ mà là chuyện TIỀN và chuyện ĐỌC ĐƯỢC.
    // Mặc định của JsonSerializer escape mọi ký tự non-ASCII, nên một lượt BA tiếng Việt đi lên model
    // dưới dạng "C\u1EA3m \u01A1n anh/ch\u1ECB…": dài gấp ~1,8 lần và tốn gấp mấy lần token, vì mỗi
    // \uXXXX là một chuỗi 6 ký tự ASCII vô nghĩa với tokenizer. Đo trên một lượt thật (log BAChat
    // 2026-09-05, 16 lượt assistant): 12.430 ký tự escape so với 6.830 ký tự thật — 5.600 ký tự trả
    // tiền cho không. Và transcript là chỗ DUY NHẤT model đọc lại các câu nó đã hỏi (xem
    // <see cref="AskedQuestionHistory"/>), nên khó đọc ở đây là hỏng thẳng vào phanh chống hỏi lại.
    // Cùng lựa chọn với CoverageMapParser / InterviewOutlookParser.
    private static readonly JsonSerializerOptions AssistantContextJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    // Dựng lại một lượt BA cũ theo đúng JSON shape mà model được yêu cầu xuất, để củng cố format ở
    // mỗi lượt. Không có việc này, model nhìn các lượt trước là văn xuôi và sẽ bỏ JSON (kèm gợi ý) từ
    // lượt thứ 2. Suggestions hỏng/cũ thì coi như mảng rỗng.
    private static string BuildAssistantContext(AgentConversation c)
    {
        // Lượt đáp câu NGOÀI PHẠM VI echo lại đúng hình dạng model đã khai (`message` rỗng + cờ), không echo
        // câu chữ cơ chế dựng: echo câu từ chối + câu hỏi chép lại là dạy model tự viết lượt này, trong khi
        // prompt bắt nó để rỗng. Câu hỏi được chép lại vẫn có mặt ở lượt BA gốc ngay phía trên.
        if (c.OffTopic)
            return JsonSerializer.Serialize(new { message = "", offTopic = true }, AssistantContextJson);

        // Parse chung với đường render transcript (ConversationTurnRenderer): null/rỗng/hỏng → mảng rỗng.
        var suggestions = ConversationTurnRenderer.ParseSuggestions(c.Suggestions);

        // "ready" echo lại ĐÚNG cờ mà lượt đó đã được lưu với (AgentConversation.ReadinessVerified: model
        // khai `ready` VÀ cổng readiness cho đứng). Trước đây nó được suy ngược từ mặt chữ của lượt, nên
        // model học lại một cờ không phải cờ nó đã khai — dạy sai chính cái trường mà nay cổng đọc.
        var ready = c.ReadinessVerified;
        // KHÔNG echo sơ đồ luồng: lượt chat không bao giờ mang bảng (BA soạn bảng luồng ngầm ở bước "Write
        // Requirement"). Bảng luồng quay lại ngữ cảnh ở khối bảng đã có (FlowMapBuilder.RenderBlock).
        // Echo cả các câu hỏi của lượt GỘP: đây là chỗ model học rằng gộp là hợp lệ VÀ học nhịp gộp của
        // chính nó. Bỏ trường này thì mọi lượt cũ trông như lượt một-câu và model trượt về một-câu-một-lượt
        // sau vài vòng — đúng kiểu trượt format mà hàm này sinh ra để chặn.
        var questions = ConversationTurnRenderer.ParseQuestions(c.Questions)
            .Select(q => new { group = q.Group, question = q.Question, suggestions = q.Suggestions, multiSelect = q.MultiSelect, openEnded = q.OpenEnded });
        return JsonSerializer.Serialize(
            new { message = c.Message, suggestions, multiSelect = c.SuggestionsMultiSelect, questions, ready },
            AssistantContextJson);
    }
}
