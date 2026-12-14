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
/// Một lượt chat với BA (luồng đồng bộ phía user): lắp ngữ cảnh (memory hai tầng, hồ sơ user, bản đồ bao
/// phủ, bối cảnh tổ chức, tài liệu nguồn) → gọi LLM → xét cổng readiness TẤT ĐỊNH trên bản đồ bao phủ
/// ngay khi BA định mời bấm "Write Requirement" → lưu lượt trả lời. Các bước sinh tài liệu nằm ở
/// <see cref="ProductBriefDraftService"/> và <see cref="RequirementDocsService"/>.
/// <para>
/// Lớp này giữ phần ĐIỀU PHỐI (chat, thử lại, sửa, soạn lại, lưu lượt). Ba phần việc lớn nằm ở lớp riêng:
/// lắp prompt — <see cref="BAChatMessageComposer"/>; nắn lượt model bằng các chốt chặn —
/// <see cref="BAChatTurnShaper"/>; lượt đọc tài liệu nguồn vừa upload — <see cref="BASourceAckService"/>.
/// Ngữ cảnh tất định của một lượt là <see cref="BAChatTurnContext"/>.
/// </para>
/// </summary>
public class BAChatService
{
    private readonly AppDbContext _db;
    private readonly ILlmClient _llm;
    private readonly SourceContextBuilder _sourceContextBuilder;
    private readonly BAChatReplyParser _replyParser;
    private readonly ConversationMemoryService _memory;
    private readonly UserMemoryService _userMemory;
    private readonly RequirementCoverageService _coverage;
    private readonly BAAgentResolver _agentResolver;
    private readonly BAConversationLog _conversationLog;
    private readonly ReportMapDraftService _reportMapDraft;
    private readonly BAChatMessageComposer _composer;
    private readonly BAChatTurnShaper _shaper;
    private readonly BASourceAckService _sourceAck;
    private readonly IServiceScopeFactory? _scopeFactory;
    private readonly string _productBriefFileName;
    private readonly BAChatTurnTracker? _turnTracker;

    /// <summary>
    /// Ngưỡng ân hạn trước khi một lượt đang chờ bị coi là ĐÃ CHẾT khi không có lượt nào đang chạy trong
    /// tiến trình (xem <see cref="BAChatTurnTracker"/>). Chỉ dùng cho các lượt KHÔNG được sổ theo dõi ghi
    /// nhận — tiến trình vừa khởi động lại, hoặc lượt do instance khác chạy — nên đủ rộng để không cắt
    /// ngang một lượt thật, mà vẫn ngắn hơn nhiều so với việc treo màn hình vĩnh viễn.
    /// </summary>
    public static readonly TimeSpan ReplyStaleAfter = TimeSpan.FromMinutes(3);

    /// <summary>
    /// Hai chip dự phòng của NHỊP TÓM TẮT KIỂM CHỨNG — bộ mà <c>requirement-chat.v4.md</c> kê sẵn cho lượt
    /// này. Lượt tóm tắt là câu ĐÓNG (gật, hoặc đòi sửa), nên nó phải có nút để bấm; thiếu nút thì model
    /// tự trượt sang hỏi độ ĐẦY ĐỦ của cả buổi phỏng vấn và nhận về một lời tuyên bố hoàn tất mà bản đồ
    /// bao phủ không hề công nhận (xem chốt chặn ở <see cref="ChatAsync"/>).
    /// </summary>
    public static IReadOnlyList<string> SummaryCheckSuggestions =>
        new[] { Loc.T("BAChatService.SummaryCheck.Confirm"), Loc.T("BAChatService.SummaryCheck.Revise") };

    public BAChatService(
        AppDbContext db,
        ILlmClient llm,
        PromptTemplateService promptTemplateService,
        SourceContextBuilder sourceContextBuilder,
        BAChatReplyParser replyParser,
        ConversationMemoryService memory,
        UserMemoryService userMemory,
        RequirementCoverageService coverage,
        OrganizationContextService orgContext,
        BAAgentResolver agentResolver,
        BAConversationLog conversationLog,
        ReportMapDraftService reportMapDraft,
        ChecklistNoteStore checklistNotes,
        IServiceScopeFactory? scopeFactory = null,
        BAChatTurnTracker? turnTracker = null,
        InterviewJudge? judge = null,
        IProjectArtifactCatalog? artifactCatalog = null)
    {
        _db = db;
        _llm = llm;
        _sourceContextBuilder = sourceContextBuilder;
        _replyParser = replyParser;
        _memory = memory;
        _userMemory = userMemory;
        _coverage = coverage;
        _agentResolver = agentResolver;
        _conversationLog = conversationLog;
        _reportMapDraft = reportMapDraft;
        // null (test/không có DI đầy đủ) ⇒ các bước chuẩn bị chạy TUẦN TỰ trên chính scope này —
        // hành vi cũ. Có factory ⇒ chạy SONG SONG, mỗi bước một scope riêng (xem PrepareTurnContextAsync).
        _scopeFactory = scopeFactory;
        // null (test) ⇒ không có sổ theo dõi lượt đang chạy: GetReplyStateAsync chỉ xét tuổi lượt user.
        _turnTracker = turnTracker;
        // Tên file Product Brief để tra bản ĐÃ DUYỆT (chế độ yêu cầu thay đổi — RequirementChangeMode).
        _productBriefFileName = (artifactCatalog ?? new ProjectArtifactCatalog()).ProductBrief.FileName;

        // Ba phần việc tách riêng (xem từng lớp). Dựng tại chỗ từ đúng các dependency của BAChatService nên
        // DI và mọi test dựng BAChatService trực tiếp không phải đổi gì.
        _composer = new BAChatMessageComposer(promptTemplateService, orgContext, checklistNotes);
        // judge null (test không cần phán quyết về nghĩa) ⇒ không có lượt trọng tài — xem BAChatTurnShaper.
        _shaper = new BAChatTurnShaper(replyParser, judge);
        _sourceAck = new BASourceAckService(db, llm, promptTemplateService, sourceContextBuilder, replyParser,
            agentResolver, conversationLog, TryCloseTurnWithFailureAsync);
    }

    /// <param name="onStatus">Callback nhận thông điệp trạng thái ngắn ("BA đang soạn trả lời…") để UI cập nhật dòng "đang suy nghĩ" khi stream.</param>
    /// <param name="onToken">Callback nhận từng đoạn text HIỂN THỊ ĐƯỢC của lời trả lời khi model đang gõ (đã lọc cú pháp JSON qua <see cref="BAChatTokenFilter"/>).</param>
    public async Task<BAChatTurnResult> ChatAsync(Guid projectId, string userMessage, Action<string>? onStatus = null, Action<string>? onToken = null, CancellationToken cancellationToken = default)
    {
        // Validate the project up front: writing an AgentConversation for a non-existent project would throw an FK DbUpdateException → HTTP 500. Return a status the controller can surface.
        // Tracked (không AsNoTracking) vì bộ nhớ hội thoại ghi thẳng ConversationSummary/SummarizedTurnCount lên entity này.
        var project = await _db.Projects.FirstOrDefaultAsync(x => x.Id == projectId, cancellationToken);
        if (project == null)
            return new BAChatTurnResult { Status = ChatWithBAResult.ProjectNotFound };

        // A missing BA agent / model is a configuration problem, not an exceptional crash: report
        // it as a result so Chat can show a friendly message instead of a 500.
        var ba = await _agentResolver.FindConfiguredAsync(cancellationToken);
        if (ba == null)
            return new BAChatTurnResult { Status = ChatWithBAResult.BaNotConfigured };

        var model = ba.AiModel!;

        await _conversationLog.AppendAsync(projectId, ba.Id, "user", userMessage, cancellationToken: cancellationToken);

        return await RunTurnGuaranteedAsync(project, ba, model, onStatus, onToken, cancellationToken);
    }

    /// <summary>
    /// <see cref="RunTurnAsync"/> + BẢO ĐẢM hội thoại không bao giờ kết thúc bằng một lượt user "cụt".
    /// <para>
    /// Lượt user được lưu TRƯỚC khi gọi LLM (để nó không biến mất khi user F5). Nếu phần sau đó ném ra
    /// ngoài — lỗi mạng/hạ tầng, DbContext hỏng, chạm trần ngân sách, host tắt giữa chừng — thì trước đây
    /// hội thoại nằm lại vĩnh viễn ở trạng thái "lượt cuối là user", tức là
    /// <see cref="GetReplyStateAsync"/> luôn báo pending: màn hình treo ở "BA đang soạn câu trả lời…",
    /// F5 cũng không thoát và không gửi được tin mới. Ở đây mọi ngoại lệ đều được ĐÓNG LƯỢT bằng một lượt
    /// assistant ⚠️ (đúng tiền tố dùng chung) để UI tô đỏ + hiện nút "Thử lại", rồi mới ném tiếp cho
    /// controller xử lý như cũ.
    /// </para>
    /// </summary>
    private async Task<BAChatTurnResult> RunTurnGuaranteedAsync(Project project, Agent ba, AiModel model, Action<string>? onStatus, Action<string>? onToken, CancellationToken cancellationToken)
    {
        try
        {
            return await RunTurnAsync(project, ba, model, onStatus, onToken, cancellationToken);
        }
        catch (Exception ex)
        {
            await TryCloseTurnWithFailureAsync(project.Id, ba.Id, ex);
            throw;
        }
    }

    /// <summary>
    /// Ghi lượt assistant ⚠️ "đóng" một lượt chat vừa vỡ. Best-effort và KHÔNG được ném: nó chạy trên
    /// đường xử lý ngoại lệ, nuốt mất lỗi gốc thì còn tệ hơn. Dùng scope DI riêng khi có (DbContext của
    /// scope hiện tại có thể chính là thứ vừa hỏng); token None vì lượt phải được lưu kể cả khi request
    /// đã bị hủy — đó chính là lúc cần nó nhất.
    /// </summary>
    private async Task TryCloseTurnWithFailureAsync(Guid projectId, Guid baId, Exception ex)
    {
        var message = Loc.T("BAChatService.TryCloseTurnWithFailureAsync", RequirementScreenText.LlmFailurePrefix, ex.Message);
        try
        {
            if (_scopeFactory != null)
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<BAConversationLog>()
                    .AppendAsync(projectId, baId, "assistant", message, cancellationToken: CancellationToken.None);
                return;
            }

            await _conversationLog.AppendAsync(projectId, baId, "assistant", message, cancellationToken: CancellationToken.None);
        }
        catch
        {
            // Ghi lượt đóng cũng hỏng (mất kết nối DB): không còn gì làm được ở đây. Cờ "stale" của
            // GetReplyStateAsync vẫn là lưới an toàn cuối để UI không treo mãi.
        }
    }

    /// <summary>
    /// Cho biết câu trả lời của BA cho lượt hiện tại còn "đang chờ": lượt hội thoại MỚI NHẤT là của
    /// người dùng (role "user") nên BA vẫn đang soạn lượt assistant tương ứng. Một lượt chat luôn kết
    /// thúc bằng một lượt assistant (câu trả lời hoặc thông báo ⚠️) và chạy với CancellationToken.None,
    /// nên dù người dùng F5/đóng tab giữa chừng thì lượt assistant VẪN được sinh và lưu — chỉ là chưa
    /// kịp. UI dùng cờ này để, sau khi tải lại trang giữa lúc BA đang trả lời, hiện lại khung "BA đang
    /// soạn…" rồi chờ câu trả lời được lưu (thay vì để bong bóng trả lời "biến mất" cho tới lần F5 sau).
    /// Global query filter đã loại các lượt đã lưu trữ (ArchivedAt != null) nên chỉ xét hội thoại hiện hành.
    /// <para>
    /// Kèm cờ <see cref="ChatReplyState.Stale"/>: lượt đang chờ đó KHÔNG bao giờ về đích nữa — không có
    /// lượt nào đang chạy trong tiến trình (<see cref="BAChatTurnTracker"/>) và lượt user đã cũ hơn
    /// <see cref="ReplyStaleAfter"/>. Xảy ra khi tiến trình khởi động lại giữa lúc BA đang trả lời, hoặc
    /// lỗi hạ tầng nuốt mất cả lượt ⚠️ đóng lượt. Không có cờ này, UI chờ mãi ⇒ treo màn hình ở
    /// "BA đang soạn câu trả lời…" và chặn luôn việc gửi tin mới, F5 cũng không thoát.
    /// </para>
    /// </summary>
    public async Task<ChatReplyState> GetReplyStateAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        // Cùng thứ tự ổn định (CreatedAt rồi Id) như RetryLastTurnAsync và mọi chỗ đọc hội thoại khác.
        var lastTurn = await _db.AgentConversations
            .Where(c => c.ProjectId == projectId)
            .OrderByDescending(c => c.CreatedAt)
            .ThenByDescending(c => c.Id)
            .Select(c => new { c.Role, c.CreatedAt })
            .FirstOrDefaultAsync(cancellationToken);

        if (lastTurn?.Role != "user")
            return new ChatReplyState(false, false);

        // Lượt đang chạy thật trong tiến trình này ⇒ cứ chờ, dù đã chờ bao lâu (model chậm vẫn về đích).
        if (_turnTracker?.IsRunning(projectId) == true)
            return new ChatReplyState(true, false);

        // Không ai đang chạy: chỉ kết luận "chết" sau ngưỡng ân hạn, để không cắt ngang lượt vừa mới bắt
        // đầu (sổ theo dõi chưa kịp ghi) hay lượt do instance khác chạy.
        var age = DateTime.UtcNow - lastTurn.CreatedAt;
        return new ChatReplyState(true, age > ReplyStaleAfter);
    }

    /// <summary>
    /// "Thử lại" lượt BA vừa LỖI (lời gọi LLM thất bại được lưu thành thông báo ⚠️): xóa đúng lượt lỗi
    /// cuối rồi chạy lại lượt chat trên transcript hiện có — KHÔNG ghi thêm lượt user nào (câu hỏi của
    /// người dùng vẫn đang nằm cuối hội thoại). Không có gì để thử lại (lượt cuối không phải thông báo
    /// lỗi — ví dụ user đã nhắn thêm, hoặc tab khác đã retry trước) ⇒ trả
    /// <see cref="ChatWithBAResult.NothingToRetry"/> để UI mời tải lại trang thay vì chạy đúp.
    /// <para>
    /// Cũng nhận lượt cuối là USER còn "cụt" (câu trả lời đã chết — xem <see cref="GetReplyStateAsync"/>):
    /// chạy lại đúng lượt đó trên transcript hiện có, không xóa gì và không ghi thêm lượt user. Đây là
    /// đường thoát cho các hội thoại đã kẹt sẵn trong DB.
    /// </para>
    /// </summary>
    public async Task<BAChatTurnResult> RetryLastTurnAsync(Guid projectId, Action<string>? onStatus = null, Action<string>? onToken = null, CancellationToken cancellationToken = default)
    {
        var project = await _db.Projects.FirstOrDefaultAsync(x => x.Id == projectId, cancellationToken);
        if (project == null)
            return new BAChatTurnResult { Status = ChatWithBAResult.ProjectNotFound };

        var ba = await _agentResolver.FindConfiguredAsync(cancellationToken);
        if (ba == null)
            return new BAChatTurnResult { Status = ChatWithBAResult.BaNotConfigured };

        // Cùng thứ tự ổn định (CreatedAt rồi Id) như mọi chỗ đọc hội thoại — lấy lượt MỚI NHẤT.
        var lastTurn = await _db.AgentConversations
            .Where(c => c.ProjectId == projectId)
            .OrderByDescending(c => c.CreatedAt)
            .ThenByDescending(c => c.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (lastTurn == null)
            return new BAChatTurnResult { Status = ChatWithBAResult.NothingToRetry };

        // Lượt user "cụt": câu trả lời cũ đã chết. Chạy lại nguyên lượt đó, không xóa gì, không ghi thêm
        // lượt user. Việc chặn chạy đúp (khi lượt đó THẬT SỰ đang được trả lời ở nơi khác) nằm ở điểm
        // vào — BAChatTurnTracker.TryBeginExclusive trong ChatStream — vì chỉ ở đó mới phân biệt được
        // "lượt của người khác" với "lượt của chính request này".
        if (lastTurn.Role == "user")
            return await RunTurnGuaranteedAsync(project, ba, ba.AiModel!, onStatus, onToken, cancellationToken);

        if (lastTurn.Role != "assistant"
            || !(lastTurn.Message ?? string.Empty).StartsWith(RequirementScreenText.LlmFailurePrefix, StringComparison.Ordinal))
            return new BAChatTurnResult { Status = ChatWithBAResult.NothingToRetry };

        // Xóa hẳn lượt lỗi (nó không phải nội dung yêu cầu — transcript vốn đã lọc bỏ nó) để lượt chạy
        // lại ghi câu trả lời mới vào đúng vị trí cuối hội thoại.
        _db.AgentConversations.Remove(lastTurn);
        await _db.SaveChangesAsync(cancellationToken);

        return await RunTurnGuaranteedAsync(project, ba, ba.AiModel!, onStatus, onToken, cancellationToken);
    }

    /// <summary>
    /// Cho BA trả lời lượt user đang nằm CUỐI hội thoại mà chưa có câu trả lời — dùng ở đầu vòng soạn
    /// Product Brief (<see cref="ProductBriefDraftService"/>) cho các đường ghi một lượt user rồi gọi thẳng
    /// vòng soạn mà không qua khung chat: ghi chú POC "hiểu sai yêu cầu" và ghi chú trên bản xem trước Brief.
    /// Trả <c>null</c> khi không có lượt nào để trả lời (lượt cuối không phải lượt user) hoặc chưa trả lời
    /// được vì thiếu project/BA — caller đi tiếp như cũ và tự báo lỗi cấu hình của nó. Lượt đó đang được trả
    /// lời ở nơi khác (một cú "Thử lại" trong khung chat) ⇒ <see cref="ChatWithBAResult.NothingToRetry"/>:
    /// câu trả lời sẽ tới từ đường kia, caller KHÔNG được soạn chồng lên.
    /// <para>
    /// Vì sao phải trả lời TRƯỚC khi soạn: cổng readiness của vòng soạn chấm theo NHÓM trên bản đồ bao phủ,
    /// nên một yêu cầu mới rơi vào nhóm đã [RÕ] lọt qua dù còn chỗ hở; còn lượt user đứng trơ ở cuối hội
    /// thoại thì khung chat coi là "câu trả lời đang soạn dở", rồi sau ngưỡng ân hạn mời "Thử lại" — và lượt
    /// BA chạy lúc đó mới hỏi, SAU khi Brief đã viết xong. Người dùng trả lời xong là thêm một vòng soạn lại
    /// (ca thật JD Library 2: ghi chú POC "≥5 trách nhiệm, tổng 100%" + "PC Level" — Brief viết trong ~2,5
    /// phút, rồi BA hỏi JD nhập từ Excel thì sao). Chạy lượt BA ở đây thì BA hỏi trước; khi BA mời soạn,
    /// lượt mời mang dấu <see cref="AgentConversation.ReadinessVerified"/> nên vòng soạn bỏ qua lần xét
    /// lại — không tốn thêm lượt chắt lọc bản đồ nào so với đường cũ.
    /// </para>
    /// <para>
    /// Ghi dấu vào sổ theo dõi lượt đang chạy để khung chat (đang chờ vì lượt cuối là user) thấy "BA đang
    /// soạn" chứ không kết luận lượt đã chết. Dấu ĐỘC QUYỀN như đường "Thử lại": hai nơi cùng trả lời một
    /// lượt user là hai câu trả lời cho cùng một câu hỏi.
    /// </para>
    /// </summary>
    public async Task<BAChatTurnResult?> AnswerPendingUserTurnAsync(Guid projectId, CancellationToken cancellationToken = default)
    {
        var lastRole = await _db.AgentConversations
            .Where(c => c.ProjectId == projectId)
            .OrderByDescending(c => c.CreatedAt)
            .ThenByDescending(c => c.Id)
            .Select(c => c.Role)
            .FirstOrDefaultAsync(cancellationToken);
        if (lastRole != "user")
            return null;

        var project = await _db.Projects.FirstOrDefaultAsync(x => x.Id == projectId, cancellationToken);
        if (project == null)
            return null;

        var ba = await _agentResolver.FindConfiguredAsync(cancellationToken);
        if (ba == null)
            return null;

        IDisposable? registration = null;
        if (_turnTracker != null && !_turnTracker.TryBeginExclusive(projectId, out registration))
            return new BAChatTurnResult { Status = ChatWithBAResult.NothingToRetry };

        using (registration)
        {
            return await RunTurnGuaranteedAsync(project, ba, ba.AiModel!, null, null, cancellationToken);
        }
    }

    /// <summary>
    /// SỬA lượt user vừa gửi rồi trả lời lại: ghi đè nội dung lượt user MỚI NHẤT bằng
    /// <paramref name="newMessage"/>, xóa lượt trả lời tương ứng (nếu đã có) và chạy lại lượt trên
    /// transcript đã sửa.
    /// <para>
    /// Không có đường này, một câu gõ nhầm/nói hụt chỉ có thể "sửa" bằng cách nhắn thêm một câu đính
    /// chính — nhưng bản đồ bao phủ, nhật ký điều đã chốt và bộ nhớ hội thoại đều đã kịp ghi nhận câu
    /// SAI, và chúng gộp lũy tiến nên câu sai đó không bao giờ biến mất khỏi ngữ cảnh.
    /// </para>
    /// <para>
    /// Vì lượt assistant bị xóa làm SỐ LƯỢT giảm đi, mọi con trỏ "đã gộp tới lượt thứ n" phải được kéo
    /// lùi xuống trước lượt user vừa sửa — nếu không, con trỏ vượt quá số lượt hiện có và mọi lượt gộp
    /// sau đó thấy delta rỗng: bản đồ/nhật ký đóng băng vĩnh viễn ở bản dựng từ câu đã bị sửa.
    /// </para>
    /// </summary>
    public Task<BAChatTurnResult> EditLastUserTurnAsync(Guid projectId, string newMessage, Action<string>? onStatus = null, Action<string>? onToken = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(newMessage))
            return Task.FromResult(new BAChatTurnResult { Status = ChatWithBAResult.NothingToRetry });

        return RerunLastUserTurnAsync(projectId, newMessage, onStatus, onToken, cancellationToken);
    }

    /// <summary>
    /// SOẠN LẠI câu trả lời cho lượt user cuối — nút "↻ thử lại" ngay trên bong bóng của người dùng: xóa
    /// câu trả lời cũ rồi chạy lại lượt trên CHÍNH câu hỏi đó. Cùng lõi với
    /// <see cref="EditLastUserTurnAsync"/>, khác đúng một điều: câu hỏi không đổi.
    /// <para>
    /// Vì sao nó không phải là <see cref="RetryLastTurnAsync"/>: đường kia chỉ ĐÓNG một lượt đã hỏng (lượt
    /// ⚠️ hoặc lượt user còn cụt) và từ chối khi hội thoại đang lành lặn — nó không được phép xóa một câu
    /// trả lời đã có, vì cú bấm sinh ra nó là cú bấm trên một trang có thể đã cũ. Đường này thì ngược lại:
    /// người dùng nhìn thấy câu trả lời và nói rõ "trả lời lại đi", nên xóa câu trả lời cũ chính là điều
    /// họ vừa yêu cầu.
    /// </para>
    /// <para>
    /// Không có nó, muốn một câu trả lời khác cho cùng câu hỏi thì chỉ còn hai đường đều sai: bấm "✎ sửa"
    /// rồi lưu lại y nguyên (nút đó cố ý KHÔNG chạy lượt nào khi nội dung không đổi), hoặc gõ thêm một câu
    /// "trả lời lại giúp mình" — mà câu đó thành một lượt user THẬT trong hội thoại và đi thẳng vào bản đồ
    /// bao phủ lẫn bộ nhớ, tức trả giá bằng chính thứ nó không định nói.
    /// </para>
    /// </summary>
    public Task<BAChatTurnResult> RegenerateLastReplyAsync(Guid projectId, Action<string>? onStatus = null, Action<string>? onToken = null, CancellationToken cancellationToken = default) =>
        RerunLastUserTurnAsync(projectId, null, onStatus, onToken, cancellationToken);

    /// <summary>
    /// Lõi dùng chung của "✎ sửa" và "↻ thử lại": xóa câu trả lời của lượt user CUỐI (nếu đã có), ghi đè
    /// nội dung lượt đó khi <paramref name="newMessage"/> khác null, kéo lùi các con trỏ gộp rồi chạy lại
    /// lượt. <paramref name="newMessage"/> = null nghĩa là giữ nguyên câu hỏi (đường soạn lại).
    /// </summary>
    private async Task<BAChatTurnResult> RerunLastUserTurnAsync(Guid projectId, string? newMessage, Action<string>? onStatus, Action<string>? onToken, CancellationToken cancellationToken)
    {
        var project = await _db.Projects.FirstOrDefaultAsync(x => x.Id == projectId, cancellationToken);
        if (project == null)
            return new BAChatTurnResult { Status = ChatWithBAResult.ProjectNotFound };

        var ba = await _agentResolver.FindConfiguredAsync(cancellationToken);
        if (ba == null)
            return new BAChatTurnResult { Status = ChatWithBAResult.BaNotConfigured };

        // Cùng thứ tự ổn định (CreatedAt rồi Id) như mọi chỗ đọc hội thoại khác.
        var turns = await _db.AgentConversations
            .Where(c => c.ProjectId == projectId)
            .OrderByDescending(c => c.CreatedAt)
            .ThenByDescending(c => c.Id)
            .Take(2)
            .ToListAsync(cancellationToken);

        if (turns.Count == 0)
            return new BAChatTurnResult { Status = ChatWithBAResult.NothingToRetry };

        // Lượt cuối là assistant ⇒ xóa nó (câu trả lời cho câu hỏi cũ / câu trả lời sắp được soạn lại),
        // lượt user cần chạy lại nằm ngay trước. Lượt cuối là user ⇒ câu trả lời chưa/không bao giờ tới,
        // chạy thẳng lượt đó (không xóa gì).
        AgentConversation userTurn;
        if (turns[0].Role == "assistant")
        {
            if (turns.Count < 2 || turns[1].Role != "user")
                return new BAChatTurnResult { Status = ChatWithBAResult.NothingToRetry };
            _db.AgentConversations.Remove(turns[0]);
            userTurn = turns[1];
        }
        else
        {
            userTurn = turns[0];
        }

        // Đường SOẠN LẠI không đụng vào câu hỏi (newMessage = null) — nó chỉ xin một câu trả lời khác.
        if (newMessage != null)
        {
            userTurn.Message = newMessage.Trim();
        }
        // Câu trả lời cũ (thứ đã đóng dấu "ngoài phạm vi" lên lượt này) vừa bị xoá ⇒ dấu đó hết căn cứ. Lượt
        // chạy lại đóng dấu lại theo câu trả lời mới (SaveTurnAsync); hạ ở đây để lượt chạy lại mà vỡ giữa
        // chừng không để lại một lượt user mang dấu của câu trả lời đã xoá.
        userTurn.OffTopic = false;
        await _db.SaveChangesAsync(cancellationToken);

        // Kéo lùi mọi con trỏ gộp về TRƯỚC lượt user vừa chạy lại. Hai lý do, và cả hai đều đúng cho cả
        // hai đường: (1) bản sửa — các bản đúc kết phải dựng lại từ nội dung MỚI; (2) xóa một lượt làm SỐ
        // LƯỢT giảm đi, nên con trỏ "đã gộp tới lượt thứ n" có thể vượt quá số lượt hiện có — lúc đó mọi
        // lượt gộp sau này thấy delta rỗng và bản đồ/nhật ký đóng băng vĩnh viễn.
        var turnCount = await _db.AgentConversations.CountAsync(c => c.ProjectId == projectId, cancellationToken);
        var beforeLastUserTurn = Math.Max(0, turnCount - 1);
        // BẢN ĐỒ BAO PHỦ không chỉ lùi con trỏ mà lùi cả NỘI DUNG: câu gốc đã được gộp vào bản đồ ở đầu
        // lượt gốc, và bản đồ gộp lũy tiến — chỉ kéo con trỏ thì lượt chạy lại chắt câu đã sửa CHỒNG LÊN
        // một bản còn chứa ý cũ, và ý đó ở lại mãi nếu câu mới không trực tiếp phủ định nó. Không có ảnh
        // chụp dùng được (dự án cũ, hoặc một lượt gộp khác đã chen vào) ⇒ lùi về hành vi cũ: chỉ kéo con
        // trỏ. Xem CoverageUndoSnapshot.
        if (!CoverageUndoSnapshot.TryRestore(project, beforeLastUserTurn))
            project.CoverageHarvestedTurnCount = Math.Min(project.CoverageHarvestedTurnCount, beforeLastUserTurn);
        project.UxDesignedTurnCount = Math.Min(project.UxDesignedTurnCount, beforeLastUserTurn);
        project.UserMemoryHarvestedTurnCount = Math.Min(project.UserMemoryHarvestedTurnCount, beforeLastUserTurn);
        project.SummarizedTurnCount = Math.Min(project.SummarizedTurnCount, beforeLastUserTurn);
        await _db.SaveChangesAsync(cancellationToken);

        return await RunTurnGuaranteedAsync(project, ba, ba.AiModel!, onStatus, onToken, cancellationToken);
    }

    // Lõi một lượt trả lời của BA. Tách khỏi ChatAsync để đường "thử lại lượt lỗi" chạy lại y hệt mà
    // không ghi thêm lượt user.
    //
    // Bốn chặng, đọc từ trên xuống: chốt ngữ cảnh tất định của lượt → lắp prompt → gọi model → nắn hình
    // dạng lượt trả lời rồi lưu.
    private async Task<BAChatTurnResult> RunTurnAsync(Project project, Agent ba, AiModel model, Action<string>? onStatus, Action<string>? onToken, CancellationToken cancellationToken)
    {
        // Các bước chuẩn bị dưới đây có thể gọi LLM (tóm tắt/bồi hồ sơ/bản đồ bao phủ) — báo trạng thái
        // để người dùng thấy BA "đang làm việc" thay vì spinner câm khi stream.
        onStatus?.Invoke(Loc.T("BAChatService.RunTurnAsync"));
        var turn = await BuildTurnContextAsync(project, ba, model, cancellationToken);

        var messages = await _composer.BuildMessagesAsync(turn, ba, cancellationToken);

        onStatus?.Invoke(Loc.T("BAChatService.RunTurnAsync.2"));

        var draft = new BAChatTurnDraft();
        var (callResult, parsedReply) = await CallForTurnAsync(turn, messages, ba, model, onToken, cancellationToken);

        if (!callResult.IsSuccess || parsedReply == null)
        {
            // Lỗi gọi model thành một lượt assistant CÓ NHÃN thay vì một HTTP 500 — nhưng không bao giờ
            // bày một lỗi API ra như thể đó là câu trả lời bình thường của BA. Tiền tố dùng chung với
            // ConversationTranscriptBuilder để transcript tổng hợp yêu cầu lọc được các lượt lỗi này ra.
            draft.Reply = Loc.T("BAChatService.RunTurnAsync.4", RequirementScreenText.LlmFailurePrefix, callResult.ErrorMessage ?? callResult.Content);
        }
        else if (parsedReply.OffTopic)
        {
            // Câu NGOÀI PHẠM VI: lượt do cơ chế dựng trọn (câu từ chối cố định + chép lại câu hỏi đang dở),
            // và KHÔNG chốt chặn nào của ShapeTurnAsync chạy trên nó. Chúng đều xét một lượt HỎI của buổi
            // phỏng vấn — chạy ở đây thì phanh chống hỏi lại thấy câu hỏi vừa chép lại là "câu đã hỏi" và
            // thay nó đi, còn chốt chặn lượt câm thì đổi lời từ chối thành lời mời bấm nút (đúng ca sinh ra
            // nhánh này). Không gọi lượt trọng tài cũng là bớt một lời gọi LLM cho một câu không có gì để phán.
            OffTopicExchange.Shape(draft, OffTopicExchange.PendingAsk(turn.Recent.Take(Math.Max(0, turn.LastUserIndex))));
        }
        else
        {
            await _shaper.ShapeTurnAsync(draft, parsedReply, turn, ba, model, cancellationToken);
        }

        return await SaveTurnAsync(turn, ba, draft, cancellationToken);
    }

    /// <summary>
    /// Gọi model một lần cho lượt và trả về kết quả gọi cùng bản đã chuẩn hoá của nó.
    /// </summary>
    private async Task<(LlmCallResult Result, BAChatReply? Parsed)> CallForTurnAsync(
        BAChatTurnContext turn, List<ChatMessage> messages, Agent ba, AiModel model,
        Action<string>? onToken, CancellationToken cancellationToken)
    {
        // BA được nhắc trả JSON {message, suggestions}: dùng structured output khi model được bật, ngược
        // lại parser luôn fallback an toàn về text thuần. Khi có onToken, luồng token thô (cú pháp JSON)
        // được lọc qua BAChatTokenFilter để chỉ phần message hiển thị được stream lên UI — ở mọi mức
        // structured output, vì mức nào cũng đi đường stream. UI vẫn nhận bản chốt ở done.
        var tokenFilter = onToken == null ? null : new BAChatTokenFilter(onToken);
        var (callResult, structuredReply) = await _llm.ChatStructuredAsync<BAChatReply>(
            model, messages, new ModelCallLogContext(turn.ProjectId, ba, "BAChat"),
            tokenFilter == null ? null : tokenFilter.Feed, cancellationToken);

        if (!callResult.IsSuccess)
            return (callResult, null);

        // Đường structured output trả thẳng BAChatReply (không qua Parse), nên phải chuẩn hoá RIÊNG:
        // trần "tối đa 4 câu hỏi một lượt" và việc hạ lượt-gộp-một-câu về đường một-câu sống trong
        // Normalize. Bỏ bước này thì các model tốt (đường mặc định) là các model KHÔNG bị chặn.
        var parsedReply = structuredReply != null
            ? _replyParser.Normalize(structuredReply)
            : _replyParser.Parse(callResult.Content);
        return (callResult, parsedReply);
    }

    /// <summary>
    /// Chốt mọi dữ kiện TẤT ĐỊNH của lượt: ba bước chuẩn bị chạy song song, tài liệu nguồn, và cổng nào
    /// đang mở. Xem <see cref="BAChatTurnContext"/> về việc vì sao chúng phải được chốt một lần.
    /// </summary>
    private async Task<BAChatTurnContext> BuildTurnContextAsync(Project project, Agent ba, AiModel model, CancellationToken cancellationToken)
    {
        // Ba bước chuẩn bị (bộ nhớ hội thoại + hồ sơ user + bản đồ bao phủ) độc lập với nhau và là phần
        // chậm nhất trước khi BA "đặt bút" — chạy SONG SONG để độ chờ mỗi lượt bằng bước chậm nhất thay vì
        // tổng ba bước. Xem PrepareTurnContextAsync về cách cô lập DbContext.
        //
        // Đã có Brief ĐÃ DUYỆT ⇒ phần hội thoại trước mốc duyệt được GỘP hẳn vào tóm tắt (một lần, lượt đầu
        // tiên sau mốc), không gửi nguyên văn nữa: bản đã duyệt chở nó. Xem RequirementChangeMode.
        var approvedBrief = await LoadApprovedBriefAsync(project.Id, cancellationToken);
        var changeMode = RequirementChangeMode.IsActive(approvedBrief, project.BriefApprovedTurnCount);
        var (memory, userMemory, coverageUpdate) = await PrepareTurnContextAsync(
            project, ba, model, changeMode ? project.BriefApprovedTurnCount : 0, cancellationToken);
        var recent = memory.RecentTurns;

        // Ba nhánh (khi chạy song song) ghi cột bộ nhớ qua context riêng — đồng bộ lại giá trị bản đồ lên
        // entity đang track để các chỗ đọc phía dưới (khối ngữ cảnh, các cổng, kết quả trả về) thấy bản tươi.
        project.RequirementCoverageMap = coverageUpdate.Map;

        // Tài liệu nguồn (ảnh/PDF) của project: gắn vào ĐÚNG lượt user mới nhất (một lần) để BA "thấy" khi trả lời,
        // thay vì lặp lại ở mọi message trong lịch sử. Model không vision ⇒ builder chỉ trả phần text bóc từ PDF.
        // Lưu ý chi phí: mỗi lượt chat là một request MỚI, nên nguồn nào còn phải đi bằng ẢNH thì lượt nào
        // cũng upload lại ảnh đó. Thứ chặn việc này là VisionSummary — nguồn đã được BA mô tả nội dung hình
        // thành chữ ở lượt xác nhận tài liệu thì từ đây chỉ còn mang phần chữ (xem SourceContextBuilder).
        // Chỉ đọc (builder không ghi gì lên entity) ⇒ AsNoTracking, khỏi track cả ExtractedText dài.
        var sources = await _db.ProjectSourceFiles
            .AsNoTracking()
            .Where(s => s.ProjectId == project.Id)
            .OrderBy(s => s.CreatedAt)
            .ToListAsync(cancellationToken);
        var lastUserIndex = recent.FindLastIndex(c => c.Role != "assistant");

        // Bảng báo cáo được RÁP NGẦM ngay trong buổi phỏng vấn (rẻ, một lời gọi, và tự im khi chưa tới lúc).
        // Phần THIẾT KẾ — bản thiết kế UX và bảng phân quyền dựng trên nó — KHÔNG chạy ở đây: chúng chạy một
        // lần ở bước "Write Requirement" (DesignPreparationService), khi phạm vi đã ngã ngũ. Thiết kế giữa buổi
        // là thiết kế trên một phạm vi còn trôi, rồi phải thiết kế lại mỗi khi nó trôi tiếp.
        await DraftReportMapAsync(project, ba, model, cancellationToken);

        // Ở chế độ yêu cầu thay đổi chỉ gửi tài liệu nguồn người dùng tải lên SAU mốc duyệt: các file trước
        // mốc đã được đọc ở buổi phỏng vấn và nội dung của chúng đã chảy vào Brief đã duyệt (khối thống kê
        // cột của một file Excel lớn là ~20.000 ký tự mỗi lượt). File mới thì Brief chưa hề thấy.
        var sourceContents = _sourceContextBuilder.Build(
            changeMode ? await SourcesAfterApprovalAsync(project, sources, cancellationToken) : sources, model);

        return new BAChatTurnContext(
            project,
            memory,
            userMemory,
            coverageUpdate,
            sources,
            sourceContents,
            // TEXT TÀI LIỆU NGUỒN ĐI Ở ĐẦU PROMPT, KHÔNG PHẢI Ở LƯỢT USER CUỐI — xem BuildMessagesAsync.
            // Chỉ tách khi lượt này KHÔNG mang ảnh: còn ảnh thì chữ phải ở cạnh ảnh của chính nguồn đó.
            SourceTextInPrefix: sourceContents.Count > 0 && !sourceContents.HasImages,
            lastUserIndex,
            // Sổ "đã hỏi rồi": bản đồ bao phủ chỉ có độ phân giải theo NHÓM, nên một nhóm chưa [RÕ] dễ
            // khiến model phát lại nguyên văn câu hỏi mở đầu của chính nhóm ấy. Danh sách câu hỏi thật —
            // kèm câu người dùng đáp từng lượt — là thứ duy nhất phân biệt được "hỏi tiếp phần còn thiếu"
            // (kể cả câu người dùng đã bỏ qua) với "hỏi lại điều vừa được trả lời".
            AskedQuestionHistory.CollectTurns(recent),
            // SỐ LƯỢT người dùng đã trả lời, đếm trên CẢ hội thoại chứ không trên `recent`: cửa sổ nguyên
            // văn bị lược bớt khi hội thoại dài, tức đúng lúc con số này bắt đầu có nghĩa. Lượt người dùng
            // vừa gửi đã được lưu trước khi vào đây nên nó nằm trong số đếm. Xem InterviewPaceBudget.
            await _db.AgentConversations.CountAsync(
                c => c.ProjectId == project.Id && c.Role == "user", cancellationToken),
            approvedBrief,
            changeMode);
    }

    /// <summary>Bản Product Brief ĐÃ DUYỆT mới nhất của dự án; null khi chưa duyệt lần nào.</summary>
    private async Task<ProjectDocumentLookup.ApprovedDocument?> LoadApprovedBriefAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var approved = await _db.ProjectDocuments
            .AsNoTracking()
            .Where(d => d.ProjectId == projectId && d.VersionName != ProjectDocument.DraftVersion && d.FileName == _productBriefFileName)
            .ToListAsync(cancellationToken);
        return ProjectDocumentLookup.GetLatestApproved(approved, _productBriefFileName);
    }

    /// <summary>
    /// Các tài liệu nguồn tải lên SAU mốc duyệt Brief — mốc thời gian là lượt hội thoại cuối cùng nằm trong
    /// mốc (<c>Project.BriefApprovedTurnCount</c>), cùng thứ tự với các con trỏ bộ nhớ.
    /// </summary>
    private async Task<List<ProjectSourceFile>> SourcesAfterApprovalAsync(Project project, List<ProjectSourceFile> sources, CancellationToken cancellationToken)
    {
        if (sources.Count == 0)
            return sources;

        var markTime = await _db.AgentConversations
            .Where(c => c.ProjectId == project.Id)
            .OrderBy(c => c.CreatedAt)
            .ThenBy(c => c.Id)
            .Skip(Math.Max(0, project.BriefApprovedTurnCount - 1))
            .Select(c => (DateTime?)c.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        return markTime == null ? sources : sources.Where(s => s.CreatedAt > markTime.Value).ToList();
    }

    /// <summary>
    /// Ráp bảng báo cáo ngay khi nhóm «Báo cáo / thống kê» vừa <c>[RÕ]</c> — xem
    /// <see cref="ReportMapDraftService"/>. Fail-open như lượt chắt lọc: lỗi thì lượt chat vẫn chạy, cổng còn
    /// mở nên lượt kế ráp lại (bước "Write Requirement" cũng ráp bù trước khi thiết kế).
    /// </summary>
    private async Task DraftReportMapAsync(Project project, Agent ba, AiModel model, CancellationToken cancellationToken)
    {
        try
        {
            await _reportMapDraft.UpdateAsync(project, ba, model, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Nuốt có chủ ý: lời gọi model lỗi đã có log ở ILlmClient, cổng còn mở nên lượt kế ráp lại.
        }
    }

    /// <summary>Prompt nền của chế độ yêu cầu thay đổi.</summary>
    /// <summary>
    /// Lượt đọc tài liệu nguồn vừa upload — xem <see cref="BASourceAckService.AcknowledgeSourcesAsync"/>.
    /// Fail-open với upload: chưa cấu hình BA / lỗi bất ngờ ⇒ trả false, upload vẫn thành công.
    /// </summary>
    public Task<bool> AcknowledgeSourcesAsync(Guid projectId, string? note = null, IReadOnlyList<ChatAttachment>? attachments = null, CancellationToken cancellationToken = default)
        => _sourceAck.AcknowledgeSourcesAsync(projectId, note, attachments, cancellationToken);

    public const string ChangeRequestPromptKey = "BusinessAnalyst/requirement-change.v1.md";

    /// <summary>Lưu lượt assistant vừa nắn xong rồi trả bản CHỐT cho endpoint streaming render tại chỗ.</summary>
    private async Task<BAChatTurnResult> SaveTurnAsync(BAChatTurnContext turn, Agent ba, BAChatTurnDraft draft, CancellationToken cancellationToken)
    {
        var project = turn.Project;
        var questionsJson = draft.Questions.Count > 0 ? JsonSerializer.Serialize(draft.Questions) : null;
        // ĐÓNG DẤU "cổng readiness đã pass ở lượt này" lên chính lượt sắp lưu — thứ mà bước soạn tài liệu
        // đọc để biết có được bỏ qua lần xét lại hay không (xem AgentConversation.ReadinessVerified).
        //
        // Suy từ bản CHỐT (`draft.Reply`) chứ không từ nhánh nào phía trên, và đó là điểm mấu chốt: nội
        // dung lượt còn bị nhiều chốt chặn sau đó viết lại — lượt câm bị thay bằng bước kế tất định (có thể
        // LÀ lời mời khi bản đồ đã đủ). Đặt cờ ở nhánh "lời mời được giữ" rồi mang xuống đây là dựng lại đúng kiểu vênh mà cột này
        // sinh ra để dẹp: cờ nói một đằng, lượt được lưu một nẻo. Bản đồ dùng để xét là bản đã gộp ở ĐẦU
        // lượt này — cùng dữ liệu mà cổng readiness đã xét, nên hai chỗ không thể lệch nhau.
        var readinessVerified = RequirementReadinessGate.IsReadinessVerifiedTurn(draft.InvitesWriteRequirement, project);
        // ĐÓNG DẤU "lượt này là lời xin tài liệu nguồn" — cùng khuôn và cùng lý do với cờ ngay trên: suy từ
        // bản CHỐT, một lần, rồi mọi lượt sau chỉ đọc cột (xem AgentConversation.SourceRequested). Lượt xin
        // file có thể do CHÍNH MODEL tự viết chứ không chỉ do cơ chế thay vào — ca đó do lượt trọng tài
        // phán (BAChatTurnDraft.AsksForFile), không còn dò chữ.
        var sourceRequested = draft.AsksForFile;

        // CẶP HỎI–ĐÁP NGOÀI PHẠM VI được đóng dấu trên CẢ HAI lượt (xem AgentConversation.OffTopic). Lượt
        // user nhận giá trị của chính câu trả lời này — đặt LẠI ở mọi lượt chứ không chỉ bật lên, vì đường
        // sửa / soạn lại chạy lại đúng lượt user đó: câu sửa có thể đã thành một câu về dự án. Lưu cùng một
        // SaveChanges với lượt BA bên dưới nên hai dấu không bao giờ lệch nhau.
        var answeredUserTurn = await _db.AgentConversations
            .Where(c => c.ProjectId == turn.ProjectId && c.Role == "user")
            .OrderByDescending(c => c.CreatedAt)
            .ThenByDescending(c => c.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (answeredUserTurn != null)
        {
            answeredUserTurn.OffTopic = draft.OffTopic;
            // Cùng khuôn: phán quyết "lượt user này nhắc tới một nguồn dữ liệu đang có" chỉ đúng ở lượt nó
            // được đưa ra, nên được đóng dấu ngay lên lượt user — suất xin file đích danh đọc cặp (lượt user
            // nhắc nguồn → lượt BA xin file) ở mọi lượt sau. Xem SourceRequestTurn.AnsweredMention.
            answeredUserTurn.MentionsSource = draft.UserMentionsSource;
        }

        var dissentChips = draft.FinalDissentChips();
        await _conversationLog.AppendAsync(turn.ProjectId, ba.Id, "assistant", draft.Reply, draft.SuggestionsJson, draft.SuggestionsMultiSelect, dissentChips.Count > 0 ? JsonSerializer.Serialize(dissentChips) : null, questionsJson: questionsJson, readinessVerified: readinessVerified, sourceRequested: sourceRequested, offTopic: draft.OffTopic, cancellationToken: cancellationToken);

        // Trả bản CHỐT (đúng bản vừa lưu) để endpoint streaming render tại chỗ — bản preview đã stream
        // có thể khác (vd lời mời bị gate thay bằng câu hỏi), client luôn thay preview bằng bản này.
        return new BAChatTurnResult
        {
            Status = ChatWithBAResult.Ok,
            Reply = draft.Reply,
            Suggestions = string.IsNullOrEmpty(draft.SuggestionsJson)
                ? new List<string>()
                : JsonSerializer.Deserialize<List<string>>(draft.SuggestionsJson) ?? new List<string>(),
            InvitesWriteRequirement = draft.InvitesWriteRequirement,
            OffTopic = draft.OffTopic,
            SuggestionsMultiSelect = draft.SuggestionsMultiSelect,
            DissentSuggestions = dissentChips,
            OpenEnded = draft.OpenEnded,
            Questions = draft.Questions,
            // Bản đồ ở thời điểm này đã gộp tới lượt user mới nhất (cập nhật đầu lượt); lượt BA vừa trả
            // lời sẽ được gộp ở lượt sau — đủ tươi cho panel tiến độ.
            Coverage = CoverageMapParser.AttachQuestions(
                CoverageMapParser.Parse(project.RequirementCoverageMap), turn.CoverageUpdate.Questions).ToList(),
            // Bản đồ KHÔNG gộp được lượt này (đã thử lại): panel tiến độ đang hiển thị bản cũ và BA vừa
            // dẫn lượt bằng bản cũ đó. Nói thẳng ra thay vì để người dùng tự đoán vì sao tiến độ đứng im.
            CoverageStale = turn.CoverageUpdate.DistillFailed
        };
    }

    /// <summary>Kết quả 3 bước chuẩn bị ngữ cảnh của một lượt chat.</summary>
    /// <param name="foldThroughTurn">Mốc mà bộ nhớ hội thoại phải gộp hết phần đứng trước (0 = không ép) — xem
    /// <see cref="ConversationMemoryService.LoadAsync"/>.</param>
    private async Task<(ConversationMemoryService.Memory Memory, string? UserMemory, RequirementCoverageService.CoverageUpdate Coverage)> PrepareTurnContextAsync(
        Project project, Agent ba, AiModel model, int foldThroughTurn, CancellationToken cancellationToken)
    {
        // Không có scope factory (unit test dựng tay) ⇒ tuần tự trên scope hiện tại — hành vi cũ.
        if (_scopeFactory == null)
        {
            var seqMemory = await _memory.LoadAsync(project, ba, model, cancellationToken, foldThroughTurn);
            var seqUserMemory = await _userMemory.UpdateAndLoadAsync(project, ba, model, cancellationToken);
            var seqCoverage = await _coverage.UpdateAndLoadAsync(project, ba, model, cancellationToken);
            return (seqMemory, seqUserMemory, seqCoverage);
        }

        // DbContext không thread-safe nên mỗi nhánh chạy trong MỘT DI scope riêng: tự load Project/BA
        // từ context của scope đó rồi gọi đúng service tương ứng. Ba nhánh ghi các CỘT KHÁC NHAU trên
        // dòng Projects (summary / con trỏ user-memory / bản đồ bao phủ) nên không giẫm nhau.
        var memoryTask = RunInScopeAsync((sp, prj, agent) =>
            sp.GetRequiredService<ConversationMemoryService>().LoadAsync(prj, agent, agent.AiModel!, cancellationToken, foldThroughTurn), project.Id, cancellationToken);
        var userMemoryTask = RunInScopeAsync((sp, prj, agent) =>
            sp.GetRequiredService<UserMemoryService>().UpdateAndLoadAsync(prj, agent, agent.AiModel!, cancellationToken), project.Id, cancellationToken);
        var coverageTask = RunInScopeAsync((sp, prj, agent) =>
            sp.GetRequiredService<RequirementCoverageService>().UpdateAndLoadAsync(prj, agent, agent.AiModel!, cancellationToken), project.Id, cancellationToken);

        await Task.WhenAll(memoryTask, userMemoryTask, coverageTask);
        return (memoryTask.Result, userMemoryTask.Result, coverageTask.Result);
    }

    // Chạy một bước chuẩn bị trong scope DI riêng (DbContext riêng). Project/BA load lại từ context của
    // scope để entity được track đúng chỗ; BA thiếu cấu hình đã bị chặn từ đầu ChatAsync nên không xảy ra.
    private async Task<T> RunInScopeAsync<T>(Func<IServiceProvider, Project, Agent, Task<T>> action, Guid projectId, CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory!.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var project = await db.Projects.FirstAsync(p => p.Id == projectId, cancellationToken);
        var ba = await scope.ServiceProvider.GetRequiredService<BAAgentResolver>().FindConfiguredAsync(cancellationToken)
                 ?? throw new InvalidOperationException("BA agent is no longer configured.");
        return await action(scope.ServiceProvider, project, ba);
    }
}
