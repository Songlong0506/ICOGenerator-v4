using ICOGenerator.Localization;
using System.Text;
using System.Text.Json;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Llm;
using ICOGenerator.Services.Prompts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using ICOGenerator.Services.Requirements.Chat;
using ICOGenerator.Services.Requirements.Coverage;
using ICOGenerator.Services.Requirements.Gates;
using ICOGenerator.Services.Requirements.Interview;
using ICOGenerator.Services.Requirements.Maps;
using ICOGenerator.Services.Requirements.Sources;
using ICOGenerator.Services.Requirements.Ux;
using ICOGenerator.Services.Llm.CallLogs;

namespace ICOGenerator.Services.Requirements.Documents;

/// <summary>
/// Bước "Write Requirement": sinh/cập nhật bản nháp Product Brief từ hội thoại BA — qua cổng readiness
/// TẤT ĐỊNH trên bản đồ bao phủ (trừ khi lượt cuối là lời mời đã qua chính cổng đó ngay trong chat, xem
/// <see cref="BAChatService"/>), dựng phần thiết kế (<see cref="DesignPreparationService"/>), soạn bằng LLM,
/// một vòng tự soát/sửa, rồi ghi file .docx. Luồng chat nằm
/// ở <see cref="BAChatService"/>; các tài liệu sau Approve nằm ở <see cref="RequirementDocsService"/>.
/// </summary>
public class ProductBriefDraftService
{
    private readonly AppDbContext _db;
    private readonly ILlmClient _llm;
    private readonly RequirementPromptBuilder _promptBuilder;
    private readonly RequirementResponseParser _responseParser;
    private readonly RequirementDocumentGenerator _documentGenerator;
    private readonly PromptTemplateService _promptTemplateService;
    private readonly SourceContextBuilder _sourceContextBuilder;
    private readonly IProjectArtifactCatalog _artifactCatalog;
    private readonly ProductBriefReviewParser _reviewParser;
    private readonly OrganizationContextService _orgContext;
    private readonly RequirementCoverageService _coverage;
    private readonly BAAgentResolver _agentResolver;
    private readonly BAConversationLog _conversationLog;
    private readonly ConversationMemoryService _memory;
    private readonly DesignPreparationService _design;
    private readonly BAChatService? _chat;

    public ProductBriefDraftService(
        AppDbContext db,
        ILlmClient llm,
        RequirementPromptBuilder promptBuilder,
        RequirementResponseParser responseParser,
        RequirementDocumentGenerator documentGenerator,
        PromptTemplateService promptTemplateService,
        SourceContextBuilder sourceContextBuilder,
        IProjectArtifactCatalog artifactCatalog,
        ProductBriefReviewParser reviewParser,
        OrganizationContextService orgContext,
        RequirementCoverageService coverage,
        BAAgentResolver agentResolver,
        BAConversationLog conversationLog,
        ConversationMemoryService memory,
        DesignPreparationService design,
        BAChatService? chat = null)
    {
        _db = db;
        _llm = llm;
        _promptBuilder = promptBuilder;
        _responseParser = responseParser;
        _documentGenerator = documentGenerator;
        _promptTemplateService = promptTemplateService;
        _sourceContextBuilder = sourceContextBuilder;
        _artifactCatalog = artifactCatalog;
        _reviewParser = reviewParser;
        _orgContext = orgContext;
        _coverage = coverage;
        _agentResolver = agentResolver;
        _conversationLog = conversationLog;
        _memory = memory;
        _design = design;
        // null (test không dựng lượt chat) ⇒ bỏ bước "BA trả lời lượt user còn treo" — vòng soạn chạy như
        // trước. DI luôn có BAChatService nên app thật luôn đi bước đó.
        _chat = chat;
    }

    /// <summary>
    /// Lượt BA đang chờ người dùng trả lời: có câu hỏi gộp, có gợi ý chọn, hoặc một dòng của lời trả lời kết thúc bằng
    /// dấu hỏi. Dấu hỏi nằm GIỮA dòng (trích một nhãn như «Bạn đang nghĩ gì?») không tính.
    /// </summary>
    internal static bool AsksSomething(BAChatTurnResult reply) =>
        reply.Questions.Count > 0
        || reply.Suggestions.Count > 0
        || reply.Reply.Split('\n').Select(l => l.Trim().TrimEnd('*', '_', ')', ' ')).Any(l => l.EndsWith('?') || l.EndsWith('？'));

    /// <param name="onProgress">Callback (kind, message, detail) báo tiến độ live cho UI; có thể null khi gọi đồng bộ.</param>
    /// <param name="onToken">Callback nhận từng token nội dung khi model soạn tài liệu, để stream "đang gõ" lên UI.</param>
    /// <param name="workflowRunId">Run liên quan để gắn chi phí token vào đúng workflow run (null nếu gọi ngoài workflow).</param>
    public async Task<RequirementDraftOutcome> GenerateOrUpdateDraftAsync(Guid projectId, Action<string, string, string?>? onProgress = null, Action<string>? onToken = null, Guid? workflowRunId = null, CancellationToken cancellationToken = default)
    {
        void Report(string kind, string message, string? detail = null) => onProgress?.Invoke(kind, message, detail);

        Report("setup", Loc.T("ProductBriefDraftService.GenerateOrUpdateDraftAsync"));

        // AsSplitQuery: ba collection Include trên một query single-query JOIN chéo thành tích Descartes
        // |Documents| × |Conversations| × |SourceFiles| dòng, mỗi dòng lặp lại cả Content tài liệu lẫn text
        // hội thoại — tách mỗi collection một query. Vẫn tracked vì generator/ghi chú bên dưới ghi lên graph này.
        var project = await _db.Projects
            .Include(x => x.Documents)
            .Include(x => x.Conversations)
            .Include(x => x.SourceFiles)
            .AsSplitQuery()
            .FirstOrDefaultAsync(x => x.Id == projectId, cancellationToken)
            ?? throw new InvalidOperationException($"Project not found: {projectId}.");

        var ba = await _agentResolver.GetRequiredAsync(cancellationToken);
        var model = ba.AiModel!;

        // KHÔNG SOẠN CHỒNG LÊN MỘT LƯỢT USER CHƯA ĐƯỢC TRẢ LỜI. Đường POC-feedback và đường ghi chú trên bản
        // xem trước ghi một lượt user (yêu cầu mới / đính chính) rồi gọi thẳng vào đây. Cho BA trả lời lượt
        // đó TRƯỚC: còn chỗ hở thì BA hỏi ngay và vòng này dừng — Brief soạn đúng một lần, sau khi người dùng
        // trả lời; đủ rồi thì BA mời, lượt mời mang dấu ReadinessVerified nên cổng readiness bên dưới bỏ qua
        // lần xét lại. Lý do (và ca thật) ở BAChatService.AnswerPendingUserTurnAsync.
        if (_chat != null && await _chat.AnswerPendingUserTurnAsync(projectId, cancellationToken) is { } reply)
        {
            // Dừng khi BA HỎI LẠI — không phải chỉ vì model quên bật cờ mời. Lượt user ở đây là một yêu cầu sửa
            // tường minh (ghi chú Brief, phản hồi POC); BA đáp "nhận hết các điểm, sẽ áp như sau…" mà không câu hỏi
            // nào thì viết luôn. Ca gốc: E2E "Bosch Connect" v2 + v3 — câu trả lời đó kèm "Chưa đủ thông tin để viết",
            // không nút nào hiện, ghi chú không bao giờ vào Brief. Cổng readiness bên dưới vẫn chấm như mọi vòng soạn.
            if (reply.Status != ChatWithBAResult.Ok || !reply.InvitesWriteRequirement && AsksSomething(reply))
            {
                Report("final", Loc.T("ProductBriefDraftService.GenerateOrUpdateDraftAsync.18"), reply.Reply);
                return RequirementDraftOutcome.NeedsMoreInfo;
            }

            // Lượt BA vừa lưu phải có trong project.Conversations (đã nạp ở đầu hàm): chính nó là thứ cổng
            // readiness bên dưới đọc. Cùng DbContext nên EF đã gắn nó vào collection; nạp lại cho chắc —
            // một query rẻ so với cái giá soạn lại.
            await _db.Entry(project).Collection(x => x.Conversations).LoadAsync(cancellationToken);
        }

        // BỘ NHỚ DÀI HẠN. Gọi cùng service mà khung chat đang dùng (summary gộp theo lô + cửa sổ lượt gần
        // nhất) chứ không dựng đường nén riêng: một đường gọi vào đây có thể chưa qua lượt chat nào để
        // summary kịp tiến (lượt BA trả lời lượt user còn treo ngay trên đã tự chạy bước này). Thường là
        // no-op đọc thuần (chỉ gọi LLM khi đã đủ một lô lượt cũ) và fail-open: tóm tắt lỗi ⇒ con trỏ đứng
        // yên ⇒ cửa sổ bên dưới không cắt gì, hội thoại đi nguyên văn như trước.
        await _memory.LoadAsync(project, ba, model, cancellationToken);

        // Transcript Hỏi–Đáp (BA hỏi / user trả lời) — KHÔNG chỉ lượt user, để câu trả lời ngắn kiểu chip
        // ("Nhân viên văn phòng") còn nguyên ngữ cảnh câu hỏi khi soạn tài liệu.
        //
        // CẮT phần đầu theo BriefContextWindow: transcript từng là input DUY NHẤT của bước này không có
        // trần, mà nó lên dây BA LẦN trong một lượt bấm (soạn → tự soát → sửa) và vượt context window thì
        // task fail thẳng. Chỉ cắt phần đã nằm trong summary (khối đi kèm prompt ngay dưới) và/hoặc trước
        // mốc duyệt Brief — hai chỗ đó chở lại đúng những lượt không còn gửi nguyên văn.
        var transcript = ConversationTranscriptBuilder.BuildWindowed(
            project.Conversations, project.SummarizedTurnCount, project.BriefApprovedTurnCount);
        var conversationTranscript = transcript.Text;

        // Tóm tắt chỉ đi kèm khi transcript ĐÃ bị cắt. Không cắt gì mà vẫn gửi ⇒ chép đôi: mọi lượt trong
        // tóm tắt lúc đó vẫn còn nguyên văn ngay bên dưới, tốn token cho đúng thứ model đã đọc.
        var conversationSummary = transcript.SkippedTurns > 0 ? project.ConversationSummary ?? "" : "";

        // Bản Brief ĐÃ DUYỆT gần nhất: bản duy nhất trong dự án có chữ ký người dùng, và cho tới nay nó
        // KHÔNG hề có trong prompt (sau Approve, dòng draft bị đổi tên thành "V{n}" nên tra "draft" trả
        // rỗng) — mọi nội dung đã duyệt phải đi vòng qua transcript mới sang được phiên bản sau.
        var approvedBrief = ProjectDocumentLookup.GetLatestApproved(project, _artifactCatalog.ProductBrief.FileName);

        if (transcript.SkippedTurns > 0)
        {
            Report("info",
                Loc.T("ProductBriefDraftService.GenerateOrUpdateDraftAsync.4", transcript.SkippedTurns, (approvedBrief != null ? Loc.T("ProductBriefDraftService.GenerateOrUpdateDraftAsync.3", approvedBrief.VersionName) : "")));
        }

        // Tài liệu nguồn (ảnh/PDF) của project → AIContent gắn kèm lượt soạn tài liệu (text PDF + ảnh nếu model vision).
        var sources = project.SourceFiles.OrderBy(s => s.CreatedAt).ToList();
        var sourceContents = _sourceContextBuilder.Build(sources, model);

        // Cổng kiểm tra: tài liệu KHÔNG được phép chứa giả định, nên còn BẤT KỲ nhóm áp dụng nào chưa
        // [RÕ] trên bản đồ bao phủ thì hỏi lại NGAY (một lượt BA trong khung chat) và KHÔNG soạn tài
        // liệu — tránh sinh tài liệu rồi vứt đi/sinh lại (tốn token). Ready suy TẤT ĐỊNH từ bản đồ
        // (RequirementReadinessGate.Evaluate) — cùng nguồn chân lý với lời mời trong chat và panel tiến
        // độ. Trước khi xét phải gộp nốt các lượt chưa distill vào bản đồ: một đường gọi vào đây có thể
        // chưa đi qua lượt chat nào để bản đồ kịp tươi.
        //
        // NGOẠI LỆ: lượt cuối hội thoại mang dấu "cổng đã verify" (AgentConversation.ReadinessVerified)
        // ⇒ chính cổng tất định này đã pass trên bản đồ hiện hành ở lượt đó, và chưa có thông tin nào mới
        // kể từ đó — xét lại chỉ tốn một lượt distill vô ích. Bỏ qua gate ở nhánh này; van "không giả
        // định" của bước soạn tài liệu (needsClarification bên dưới) vẫn là chốt chặn cuối nên chất lượng
        // tài liệu không đổi.
        //
        // Đọc CỜ chứ không đọc chữ trong lượt cuối: bản trước dò cụm "Write Requirement" trong transcript,
        // nên mọi đường ghi thêm một lượt sau lời mời đều xoá tín hiệu — kể cả đường KHÔNG mang thông tin
        // mới. Ca đã gãy: cổng soát mâu thuẫn ghi cặp lượt "chốt lại điểm mâu thuẫn" rồi submit ngay, vòng
        // soạn rơi vào nhánh else, bản đồ vừa distill lại hạ đúng nhóm vừa được chốt xuống [MỘT PHẦN]
        // (prompt requirement-coverage.v5 § "Người dùng đính chính một nhóm" đọc câu chốt lại như một lời
        // đính chính) ⇒ NeedsMoreInfo, và người dùng phải bấm "Write Requirement" lần thứ hai.
        if (RequirementReadinessGate.IsReadinessVerifiedLatestTurn(project.Conversations))
        {
            Report("thinking", Loc.T("ProductBriefDraftService.GenerateOrUpdateDraftAsync.5"), conversationTranscript);
        }
        else
        {
            Report("thinking", Loc.T("ProductBriefDraftService.GenerateOrUpdateDraftAsync.6"), conversationTranscript);
            // Lượt gộp lỗi ⇒ bản đồ trả về là bản CŨ; cổng vẫn xét trên nó (fail-closed như cũ — thiếu
            // thông tin thì chặn, không bao giờ nới ra vì một lời gọi hỏng).
            var coverage = await _coverage.UpdateAndLoadAsync(project, ba, model, cancellationToken);
            // Hội thoại đi kèm để cổng không phát lại đúng câu chặn của lần bấm nút trước: người dùng bấm
            // "Write Requirement" hai lần mà chưa bổ sung gì là ca thường, và hai lượt giống hệt nhau đọc
            // lên như thể hệ thống không nhớ mình vừa hỏi gì.
            project.RequirementCoverageMap = coverage.Map;
            var readiness = RequirementReadinessGate.Evaluate(project, coverage.Questions, project.Conversations);
            if (!readiness.Ready)
            {
                var question = string.IsNullOrWhiteSpace(readiness.Message)
                    ? Loc.T("ProductBriefDraftService.GenerateOrUpdateDraftAsync.7")
                    : readiness.Message;
                // Không kèm chip: câu chặn của cổng là câu MỞ (xin mẩu thông tin còn thiếu), ô nhập của
                // khung chat là chỗ trả lời — xem RequirementReadiness.OpenEnded.
                await _conversationLog.AppendAsync(projectId, ba.Id, "assistant", question, cancellationToken: cancellationToken);

                Report("final", Loc.T("ProductBriefDraftService.GenerateOrUpdateDraftAsync.8"), question);
                return RequirementDraftOutcome.NeedsMoreInfo;
            }
        }

        // PHẦN THIẾT KẾ (bảng luồng → bảng báo cáo → bản thiết kế UX → bảng phân quyền) chạy Ở ĐÂY, sau cổng
        // readiness — không trong buổi phỏng vấn: tới lúc này phạm vi đã ngã ngũ nên một lần ráp/thiết kế đọc trọn
        // hội thoại là đủ. Brief đọc mục "Luồng sử dụng điển hình" từ bảng luồng và "Các màn hình chính" từ bản thiết
        // kế (BuildDistilledState), nên một trong hai lỗi thì DỪNG (fail-closed) thay vì soạn một tài liệu thiếu
        // luồng hoặc thiếu màn hình. Xem DesignPreparationService.
        if (await _design.PrepareAsync(project, ba, model, onProgress, cancellationToken) is { } designFailure)
            throw new InvalidOperationException(designFailure);

        Report("thinking", Loc.T("ProductBriefDraftService.GenerateOrUpdateDraftAsync.9"), conversationTranscript);

        // Bối cảnh tổ chức + đơn vị yêu cầu: để tài liệu dùng ĐÚNG tên phòng ban/HoD thật (mục phạm vi,
        // stakeholder) thay vì "TBD"/tên bịa. Cùng một khối này được đưa vào cả vòng tự soát/sửa bên dưới
        // để reviewer không coi các tên thật đó là chi tiết "tự thêm ngoài hội thoại".
        var organizationContext = await _orgContext.BuildCombinedContextAsync(project.OrgUnitCode, cancellationToken);

        // Chỉ mục của chính hội thoại (bản đồ bao phủ / điểm còn tồn đọng) — đi kèm cả
        // lượt soạn, lượt tự soát và lượt sửa. Xem RequirementPromptBuilder.DistilledStateSection.
        var distilledState = BuildDistilledState(project);

        var prompt = _promptBuilder.BuildProductBrief(
            project,
            conversationTranscript,
            ProjectDocumentLookup.GetContent(project, _artifactCatalog.ProductBrief.FileName, "draft"),
            organizationContext,
            distilledState,
            conversationSummary,
            approvedBrief);

        // Lượt user mang prompt soạn tài liệu + tài liệu nguồn (text/ảnh) đính kèm. Không có nguồn ⇒ chỉ một
        // TextContent, tương đương đường cũ.
        var userContents = new List<AIContent> { new TextContent(prompt) };
        userContents.AddRange(sourceContents.Contents);
        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, _promptTemplateService.Get("BusinessAnalyst/product-brief.v3.md")),
            new(ChatRole.User, userContents)
        };

        Report("tool", Loc.T("ProductBriefDraftService.GenerateOrUpdateDraftAsync.10"));

        var (callResult, structuredDraft) = await _llm.ChatStructuredAsync<BAProductBriefResult>(
            model, messages, new ModelCallLogContext(projectId, ba, "BAProductBrief", workflowRunId), onToken, cancellationToken);

        // On a failed call, do NOT fall through to the template fallback: it would fabricate documents from the raw user message and report success, hiding the failure. Fail the task instead.
        if (!callResult.IsSuccess)
        {
            var detail = callResult.ErrorMessage ?? callResult.Content;
            Report("error", Loc.T("ProductBriefDraftService.GenerateOrUpdateDraftAsync.11"), detail);
            throw new InvalidOperationException($"LLM call failed: {detail}");
        }

        Report("observation", Loc.T("ProductBriefDraftService.GenerateOrUpdateDraftAsync.12"));

        // Structured output (when enabled) yields a typed result; otherwise parse the text. Both go through
        // the same normalization so downstream sees fully-populated sections.
        var result = structuredDraft != null
            ? _responseParser.Normalize(structuredDraft)
            : _responseParser.ParseProductBrief(callResult.Content, project, conversationTranscript);

        // Van thoát "không giả định" (lớp chốt chặn cuối sau cổng readiness — bắt phần bản đồ bao phủ
        // lỡ chấm [RÕ] non): model soạn tài liệu phát hiện còn điểm PHẢI tự giả định mới viết được thì
        // trả câu hỏi thay vì viết bừa. Xử lý y hệt đường cổng chặn: đẩy câu hỏi vào khung chat, KHÔNG sinh file.
        if (result.NeedsClarification)
        {
            var clarify = string.IsNullOrWhiteSpace(result.ClarifyingQuestion)
                ? Loc.T("ProductBriefDraftService.GenerateOrUpdateDraftAsync.13")
                : result.ClarifyingQuestion;

            await _conversationLog.AppendAsync(projectId, ba.Id, "assistant", clarify,
                result.ClarifyingSuggestions.Count > 0
                    ? JsonSerializer.Serialize(result.ClarifyingSuggestions)
                    : null,
                cancellationToken: cancellationToken);

            Report("final", Loc.T("ProductBriefDraftService.GenerateOrUpdateDraftAsync.14"), clarify);
            return RequirementDraftOutcome.NeedsMoreInfo;
        }

        // Vòng TỰ SOÁT (đúng một vòng): reviewer đối chiếu bản nháp với hội thoại (bỏ sót/sai lệch/tự
        // thêm/giả định còn sót/thiếu mục) rồi sửa nếu có vấn đề. Fail-open toàn tuyến — soát/sửa lỗi thì dùng bản nháp đầu.
        result = await ReviewAndReviseDraftAsync(project, ba, model, conversationTranscript, organizationContext, distilledState, conversationSummary, approvedBrief, result, Report, onToken, workflowRunId, cancellationToken);

        Report("tool", Loc.T("ProductBriefDraftService.GenerateOrUpdateDraftAsync.15"));

        await _documentGenerator.GenerateProductBriefDraftFiles(project, ba.Id, result);

        // SOẠN XONG KHÔNG SINH BONG BÓNG BA TRONG KHUNG CHAT. Ngay trên khung chat, panel tiến độ của
        // chính vòng soạn này đã có mốc "Đã tạo/cập nhật tài liệu." kèm giờ và băng kết thúc
        // "✓ Tài liệu đã sẵn sàng · Xem Product Brief" — băng đó vừa nói việc vừa xong vừa chở ĐƯỜNG ĐI
        // TIẾP (mở thẳng bản xem trước). Thêm một lượt BA kể lại "đã soạn xong Product Brief, gồm mục
        // tiêu, người dùng…" là lần thứ hai nói cùng một điều, lại nằm DƯỚI cái băng có link nên nó đẩy
        // hành động thật (đọc Brief → Approve) xuống thấp hơn. Cùng luật (và cùng lý do) với bản tổng kết
        // đã gỡ ở cổng "done" và với lời mời tạo tài liệu không có bong bóng riêng — xem Index.cshtml:
        // hai khung liền nhau nói đúng một điều thì khung có NÚT/LINK là khung được giữ.
        //
        // Lời tóm tắt của model KHÔNG mất: nó là `detail` của mốc "final" ngay dưới đây (feed render thành
        // ô "chi tiết" bung ra được), đúng chỗ dành cho phần kể lại. Vì vậy phép chép đè AssistantMessage
        // của bản nháp đầu lên bản sửa trong ReviewAndReviseDraftAsync vẫn còn nguyên lý do tồn tại.
        var assistantMessage = string.IsNullOrWhiteSpace(result.AssistantMessage)
            ? Loc.T("ProductBriefDraftService.GenerateOrUpdateDraftAsync.16")
            : result.AssistantMessage;

        // SaveChanges TƯỜNG MINH: generator chỉ ghi lên change tracker (document + revision), trước đây
        // được flush ké theo AppendAsync của lượt BA ngay chỗ này. Gỡ lượt đó mà quên dòng này thì vòng
        // soạn chạy xong, file .docx nằm trên đĩa, còn DB không có bản draft nào.
        await _db.SaveChangesAsync(cancellationToken);

        Report("final", Loc.T("ProductBriefDraftService.GenerateOrUpdateDraftAsync.17"), assistantMessage);
        return RequirementDraftOutcome.Generated;
    }

    // Vòng TỰ SOÁT bản nháp Product Brief + một vòng sửa duy nhất. Fail-open ở mọi nhánh: lời gọi soát
    // lỗi / parse hỏng ⇒ coi như đạt; lời gọi sửa lỗi / bản sửa rỗng ⇒ giữ bản nháp đầu. Vòng soát là
    // call nhẹ (chỉ trả danh sách vấn đề); vòng sửa chỉ chạy khi thật sự có vấn đề.
    private async Task<BAProductBriefResult> ReviewAndReviseDraftAsync(
        Project project,
        Agent ba,
        AiModel model,
        string conversationTranscript,
        string organizationContext,
        string distilledState,
        string conversationSummary,
        ProjectDocumentLookup.ApprovedDocument? approvedBrief,
        BAProductBriefResult draft,
        Action<string, string, string?> report,
        Action<string>? onToken,
        Guid? workflowRunId,
        CancellationToken cancellationToken)
    {
        // Không có nội dung để soát (model trả rỗng, hoặc fallback khung) thì soát cũng vô ích.
        if (string.IsNullOrWhiteSpace(draft.ProductBrief.Content))
            return draft;

        report("thinking", Loc.T("ProductBriefDraftService.ReviewAndReviseDraftAsync"), null);

        var reviewMessages = new List<ChatMessage>
        {
            new(ChatRole.System, _promptTemplateService.Get("BusinessAnalyst/product-brief-review.v2.md")),
            new(ChatRole.User, _promptBuilder.BuildProductBriefReview(project, conversationTranscript, draft.ProductBrief.Content, organizationContext, distilledState, conversationSummary, approvedBrief))
        };

        var (reviewCall, structuredReview) = await _llm.ChatStructuredAsync<ProductBriefReview>(
            model, reviewMessages, new ModelCallLogContext(project.Id, ba, "BAProductBriefReview", workflowRunId), cancellationToken: cancellationToken);

        if (!reviewCall.IsSuccess)
        {
            report("observation", Loc.T("ProductBriefDraftService.ReviewAndReviseDraftAsync.2"), reviewCall.ErrorMessage);
            return draft;
        }

        var review = structuredReview != null
            ? _reviewParser.Normalize(structuredReview)
            : _reviewParser.Parse(reviewCall.Content);

        if (review.Issues.Count == 0)
        {
            report("observation", Loc.T("ProductBriefDraftService.ReviewAndReviseDraftAsync.3"), null);
            return draft;
        }

        report("tool", Loc.T("ProductBriefDraftService.ReviewAndReviseDraftAsync.4", review.Issues.Count),
            string.Join("\n", review.Issues.Select(i => "- " + i)));

        var revisionMessages = new List<ChatMessage>
        {
            new(ChatRole.System, _promptTemplateService.Get("BusinessAnalyst/product-brief.v3.md")),
            new(ChatRole.User, _promptBuilder.BuildProductBriefRevision(project, conversationTranscript, draft.ProductBrief.Content, review.Issues, organizationContext, distilledState, conversationSummary, approvedBrief))
        };

        var (revisionCall, structuredRevision) = await _llm.ChatStructuredAsync<BAProductBriefResult>(
            model, revisionMessages, new ModelCallLogContext(project.Id, ba, "BAProductBriefRevision", workflowRunId), onToken, cancellationToken);

        if (!revisionCall.IsSuccess)
        {
            report("observation", Loc.T("ProductBriefDraftService.ReviewAndReviseDraftAsync.5"), revisionCall.ErrorMessage);
            return draft;
        }

        // Đường sửa dùng TryParse STRICT (không fallback template): bản sửa hỏng/rỗng thì giữ bản nháp
        // đầu — thà thiếu một vòng đánh bóng còn hơn ghi đè bản tốt bằng khung "Cần làm rõ".
        var revised = structuredRevision != null
            ? _responseParser.Normalize(structuredRevision)
            : _responseParser.TryParseProductBrief(revisionCall.Content);

        // Vòng sửa không được "trả bóng" needsClarification (prompt đã cấm): tới đây bản nháp đã tồn tại,
        // vấn đề dạng tự thêm/giả định phải sửa bằng cách xóa nội dung đó. Model vẫn cố trả cờ ⇒ coi như
        // bản sửa không hợp lệ, giữ bản nháp đầu.
        if (revised == null || revised.NeedsClarification || string.IsNullOrWhiteSpace(revised.ProductBrief.Content))
        {
            report("observation", Loc.T("ProductBriefDraftService.ReviewAndReviseDraftAsync.6"), null);
            return draft;
        }

        // Lời tóm tắt cuối lượt (nay là `detail` của mốc "final") KHÔNG lấy từ vòng sửa. Vòng tự soát là
        // đối thoại GIỮA CÁC AGENT: bản sửa viết assistantMessage kể lại chính các vấn đề vừa sửa ("bỏ
        // cụm ...", "dùng đúng thuật ngữ 'orgUnit'"), thứ chỉ có nghĩa với người đã đọc danh sách vấn đề
        // của reviewer. Người dùng bấm "Write Requirement" thì thứ họ cần đọc là tài liệu vừa soạn có
        // những gì — đúng assistantMessage của bản nháp đầu. Giữ nguyên nó; vòng sửa chỉ thay NỘI DUNG
        // tài liệu. Danh sách vấn đề của reviewer vẫn xem được ở mốc "tool" ngay trên feed và ở AI Call Logs.
        revised.AssistantMessage = draft.AssistantMessage;

        report("observation", Loc.T("ProductBriefDraftService.ReviewAndReviseDraftAsync.7"), null);
        return revised;
    }

    // Chỉ mục của chính hội thoại cho lượt soạn/soát/sửa Brief: các danh sách máy đã chắt sau mỗi lượt
    // chat (RequirementCoverageService). KHÔNG phải nguồn thông tin mới — mọi dòng ở đây đều đã có trong
    // transcript — nhưng là thứ biến "đừng bỏ sót yêu cầu nào" từ một lời dặn thành một phép đối chiếu
    // đếm được: mỗi mục phải tìm được chỗ tương ứng trong tài liệu.
    // Rỗng (dự án chưa chắt được gì) ⇒ chuỗi rỗng, prompt trở về đúng hình dạng cũ.
    private static string BuildDistilledState(Project project)
    {
        var sb = new StringBuilder();
        // Hai cột lưu JSON, nạp vào prompt dạng bullet (xem InterviewOutlookParser). Danh sách tồn đọng
        // đi vào đây KHÔNG kèm nhãn nhóm: nhãn là từ vựng nội bộ của bản đồ bao phủ, còn bước soạn Brief
        // viết cho người dùng nghiệp vụ đọc.

        // BẢN ĐỒ BAO PHỦ. Trước đây khối này KHÔNG có ở đây, và điều đó chỉ vô hại chừng nào `known` còn
        // là một ô tóm tắt hai câu — chép lại của transcript, nên bỏ đi không mất gì. Từ khi nó là danh
        // sách các điều người dùng đã nói, chắt theo 11 nhóm, thì nó chở thứ transcript ở đây KHÔNG còn
        // chở: buổi phỏng vấn dài thì BriefContextWindow đã nén các lượt cũ khỏi phần nguyên văn, và bản
        // đồ là chỗ duy nhất còn giữ chi tiết của chúng ở dạng đọc được.
        //
        // KHÔNG gắn câu hỏi vào (AttachQuestions): phần còn treo đã có khối riêng ngay bên dưới, và in
        // hai lần thì bước soạn đọc một mẩu hỏi thành hai vấn đề khác nhau.
        AppendBlock(sb, "Bản đồ bao phủ yêu cầu (điều người dùng đã nói, chắt theo 11 nhóm — mỗi mẩu phải tìm được chỗ trong tài liệu)",
            CoverageMapParser.ToText(CoverageMapParser.Parse(project.RequirementCoverageMap)));
        // Danh sách tồn đọng KHÔNG chặn cổng readiness (cổng suy tất định từ bản đồ bao phủ). Ở đây nó có
        // tác dụng ngược lại và đúng chỗ: mục nào còn treo mà tài liệu buộc phải nói tới thì bước soạn
        // phải dùng van needsClarification, thay vì tự chọn một cách hiểu rồi viết ra như điều đã chốt.
        AppendBlock(sb, "Điểm cần làm rõ còn tồn đọng (CHƯA ai chốt — không được tự chọn một cách hiểu; cần tới mà chưa có thì dùng van needsClarification)",
            InterviewOutlookParser.ToText(InterviewOutlookParser.ParseOpenQuestions(project.OpenQuestions)));
        // BẢN THIẾT KẾ UX: mục "Các màn hình chính" của Brief là ĐÚNG các màn này. Trước đây Brief tự đếm lại màn
        // hình từ hội thoại, và danh sách thứ hai đó lệch với spec ở lượt đối chiếu Brief ↔ Spec (spec đi theo
        // phạm vi màn hình, Brief đi theo trí nhớ của model) — vòng sửa parity rồi kéo spec về phía Brief sai.
        AppendBlock(sb, "Các màn hình của ứng dụng (bản thiết kế UX — mục «Các màn hình chính» liệt kê ĐÚNG các màn này, đúng thứ tự, mỗi màn MỘT bullet `**<Tên màn hình>**: <mô tả dễ hiểu: ai dùng, làm được gì>`; giữ nguyên tên màn hình, không thêm/bớt màn)",
            UxBlueprintRenderer.RenderBriefBlock(project.UxBlueprint));
        // BẢNG LUỒNG BA ráp (FlowMapDraftService, chạy ngay trước ở DesignPreparationService): mục "Luồng sử dụng
        // điển hình" của Brief kể lại ĐÚNG các luồng này. Đó là chỗ DUY NHẤT người dùng đọc các luồng chính /
        // ngoại lệ mà BA đã định ra — họ không rà bảng nào trong khung chat — nên Brief kể một bộ luồng khác
        // với bảng là để người dùng duyệt một thứ, còn spec và POC dựng theo một thứ khác. Ghi chú của người
        // dùng trên mục đó thành lượt hội thoại mới ⇒ bảng được ráp lại ở vòng soạn kế.
        AppendBlock(sb, "Các luồng nghiệp vụ của ứng dụng (BA ráp từ hội thoại — mục «Luồng sử dụng điển hình» kể ĐÚNG các luồng này, đúng thứ tự, cả luồng chính lẫn luồng ngoại lệ; giữ nguyên tên luồng)",
            FlowMapBuilder.RenderBlock(project.FlowMap));

        return sb.ToString().TrimEnd();
    }

    private static void AppendBlock(StringBuilder sb, string heading, string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return;

        if (sb.Length > 0)
            sb.AppendLine();
        sb.AppendLine($"### {heading}");
        sb.AppendLine(content.Trim());
    }
}
