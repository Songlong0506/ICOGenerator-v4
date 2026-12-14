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
/// Lượt "BA đọc tài liệu nguồn vừa upload" của <see cref="BAChatService"/>: gọi model đọc file mới, lưu lượt
/// tóm tắt, chốt bảng cột cho bảng tính và cất phần mô tả ảnh. Không phải lượt chat thường — nó có prompt,
/// phạm vi file và dữ liệu đi kèm riêng.
/// </summary>
internal sealed class BASourceAckService
{
    private readonly AppDbContext _db;
    private readonly ILlmClient _llm;
    private readonly PromptTemplateService _promptTemplateService;
    private readonly SourceContextBuilder _sourceContextBuilder;
    private readonly BAChatReplyParser _replyParser;
    private readonly BAAgentResolver _agentResolver;
    private readonly BAConversationLog _conversationLog;
    // Đóng lượt dở bằng một lượt ⚠️ — dùng chung đường của lượt chat thường (BAChatService), không bao giờ throw.
    private readonly Func<Guid, Guid, Exception, Task> _closeTurnWithFailure;

    public BASourceAckService(
        AppDbContext db,
        ILlmClient llm,
        PromptTemplateService promptTemplateService,
        SourceContextBuilder sourceContextBuilder,
        BAChatReplyParser replyParser,
        BAAgentResolver agentResolver,
        BAConversationLog conversationLog,
        Func<Guid, Guid, Exception, Task> closeTurnWithFailure)
    {
        _db = db;
        _llm = llm;
        _promptTemplateService = promptTemplateService;
        _sourceContextBuilder = sourceContextBuilder;
        _replyParser = replyParser;
        _agentResolver = agentResolver;
        _conversationLog = conversationLog;
        _closeTurnWithFailure = closeTurnWithFailure;
    }

    /// <summary>
    /// Sau khi người dùng upload tài liệu nguồn: BA đọc các nguồn MỚI, tóm tắt những gì hiểu được và xin
    /// xác nhận — thêm MỘT lượt assistant vào hội thoại. Bắt lỗi đọc-nhầm-tài-liệu ngay đầu vào thay vì để
    /// nó thấm vào Product Brief. Lượt USER (ghi chú + danh sách file đính kèm) được lưu NGAY khi có gì để
    /// lưu — bubble hiển thị ảnh trong hội thoại như ChatGPT/Claude, kể cả khi bước đọc phía sau lỗi.
    /// Lời gọi LLM lỗi / trả rỗng ⇒ lưu một lượt assistant ⚠️ (cùng tiền tố với lượt chat thường) để UI
    /// tô đỏ + hiện nút "Thử lại" thay vì im lặng khiến người dùng tưởng BA không trả lời.
    /// Fail-open với upload: chưa cấu hình BA / lỗi bất ngờ ⇒ trả false, upload vẫn thành công như cũ.
    /// </summary>
    internal async Task<bool> AcknowledgeSourcesAsync(Guid projectId, string? note, IReadOnlyList<ChatAttachment>? attachments, CancellationToken cancellationToken)
    {
        // Lượt user (ghi chú/ảnh) được ghi bên trong try; giữ lại id BA + cờ đã-ghi ở ngoài để nhánh
        // catch còn ĐÓNG được lượt bằng một lượt ⚠️ thay vì để hội thoại cụt ở lượt user (xem
        // RunTurnGuaranteedAsync — cùng một cái bẫy "màn hình treo ở BA đang soạn…").
        Guid? baId = null;
        var userTurnAppended = false;
        try
        {
            var project = await _db.Projects.FirstOrDefaultAsync(x => x.Id == projectId, cancellationToken);
            if (project == null)
                return false;

            var ba = await _agentResolver.FindConfiguredAsync(cancellationToken);
            if (ba == null)
                return false;
            var model = ba.AiModel!;
            baId = ba.Id;

            // Lưu lượt user TRƯỚC các bước có thể lỗi: ghi chú (nếu có) + danh sách file vừa đính kèm để
            // bubble render ảnh ngay trong hội thoại. Không ghi chú, không file ⇒ không thêm lượt nào.
            var trimmedNote = note?.Trim();
            var attachmentsJson = attachments is { Count: > 0 } ? JsonSerializer.Serialize(attachments) : null;
            if (!string.IsNullOrEmpty(trimmedNote) || attachmentsJson != null)
            {
                await _conversationLog.AppendAsync(projectId, ba.Id, "user", trimmedNote ?? string.Empty, attachmentsJson: attachmentsJson, cancellationToken: cancellationToken);
                userTurnAppended = true;
            }

            var sources = await _db.ProjectSourceFiles
                .AsNoTracking()
                .Where(s => s.ProjectId == projectId)
                .OrderBy(s => s.CreatedAt)
                .ToListAsync(cancellationToken);
            var sourceContents = _sourceContextBuilder.Build(sources, model);
            if (sourceContents.Count == 0)
            {
                // Không có gì đọc được (model không vision với ảnh / PDF scan). Nếu người dùng vừa gửi từ
                // khung chat thì nói rõ lý do thay vì im lặng — họ còn đường khác (gõ tóm tắt nội dung ảnh).
                if (!string.IsNullOrEmpty(trimmedNote) || attachmentsJson != null)
                    await _conversationLog.AppendAsync(projectId, ba.Id, "assistant",
                        Loc.T("BAChatService.AcknowledgeSourcesAsync"),
                        cancellationToken: cancellationToken);
                return false;
            }

            var scope = BuildSourceAckScope(sources, attachments);

            // Ghi chú người dùng gõ cạnh ảnh (nếu có) → BA đọc đúng trọng tâm thay vì tóm tắt chung chung.
            // Câu này GỌI TÊN đúng các file vừa gửi: câu cũ ("đây là các tài liệu nguồn tôi vừa đính kèm")
            // đứng trước text của mọi nguồn nên nó khai man rằng file cũ cũng vừa được gửi.
            var justSentList = string.Join(", ", scope.JustSentFiles);
            var promptText = string.IsNullOrEmpty(trimmedNote)
                ? Loc.T("BAChatService.AcknowledgeSourcesAsync.2", justSentList)
                : Loc.T("BAChatService.AcknowledgeSourcesAsync.3", justSentList, trimmedNote);

            var userContent = new List<AIContent> { new TextContent(promptText) };
            userContent.AddRange(sourceContents.Contents);

            var messages = new List<ChatMessage>
            {
                new(ChatRole.System, _promptTemplateService.Get("BusinessAnalyst/source-ack.v3.md")),
                new(ChatRole.System, BASourceAckPrompt.ColumnScope(scope.PendingColumnFiles)
                    + "\n\n" + BASourceAckPrompt.ReadbackScope(scope.JustSentFiles, scope.EarlierFiles))
            };

            // Bối cảnh hội thoại: không có nó thì "đối chiếu file với điều người dùng đã kể" là một lệnh
            // không thi hành nổi — xem BASourceAckPrompt.ConversationContext.
            var conversation = await LoadAckConversationContextAsync(project, cancellationToken);
            if (conversation.Length > 0)
                messages.Add(new ChatMessage(ChatRole.System, conversation));

            messages.Add(new ChatMessage(ChatRole.User, userContent));

            var (callResult, parsed, callError) = await CallSourceAckAsync(projectId, ba, model, messages, cancellationToken);

            var reply = callResult is { IsSuccess: true } ? (parsed ?? _replyParser.Parse(callResult.Content)) : null;
            // Lượt phải gửi lại mà bỏ ảnh có kèm một dòng dặn dò NỘI BỘ cho model; model yếu hay chép nguyên
            // văn dòng đó vào câu trả lời. Dọn TRƯỚC vòng kiểm tra rỗng bên dưới: một lượt mà nội dung chỉ
            // gồm đúng dòng dặn dò ấy là lượt model chưa nói gì của riêng nó, phải rơi vào nhánh ⚠️ (có nút
            // "Thử lại") chứ không phải hiện lên thành một bong bóng trống.
            if (reply != null)
                reply.Message = EndpointQuirks.StripInternalNotices(reply.Message);
            if (reply == null || string.IsNullOrWhiteSpace(reply.Message))
            {
                // Trước đây chỗ này return false im lặng: ghi chú của user đã hiện trong hội thoại nhưng BA
                // "mất tích". Lưu lượt ⚠️ như RunTurnAsync để UI tô đỏ + nút "Thử lại" (retry xóa lượt lỗi
                // rồi chạy lại lượt chat thường — tài liệu nguồn vẫn được đính vào lượt user mới nhất).
                var detail = callError ?? callResult?.ErrorMessage ?? callResult?.Content;
                await _conversationLog.AppendAsync(projectId, ba.Id, "assistant",
                    Loc.T("BAChatService.AcknowledgeSourcesAsync.4", RequirementScreenText.LlmFailurePrefix, detail),
                    cancellationToken: cancellationToken);
                return false;
            }

            // BẢNG CỘT cho các nguồn dạng bảng tính (xem SourceColumnMapBuilder). Structured output tắt ⇒
            // parsed null ⇒ thử đọc lại từ raw content, đúng như phần SourceNotes bên dưới.
            var proposedColumns = parsed?.Columns
                ?? LlmJson.TryDeserialize<BASourceAckReply>(callResult?.Content, requireKnownProperty: true)?.Columns;
            var columnRows = BuildColumnMapRows(sources, proposedColumns);

            // LƯU LUÔN phạm vi cột BA vừa chốt vào chính file nguồn — người dùng không phải rà hay gửi bảng.
            // Đây là thứ RealSampleDataReader lọc dữ liệu mẫu theo, SourceContextBuilder đính vào mọi lượt
            // sau và bản đồ bao phủ coi là phần "bộ cột" đã xong. Bảng vẫn được ghi lên lượt assistant
            // (cột ColumnMap) để bong bóng của lượt này mở ra "Xem / sửa bảng cột" được.
            await SaveColumnMapsAsync(projectId, columnRows, cancellationToken);
            var columnMapJson = columnRows.Count > 0 ? JsonSerializer.Serialize(columnRows) : null;

            // Chip của lượt này là phương án trả lời CÂU HỎI KẾT (prompt bắt kết bằng đúng một câu hỏi khai
            // thác) — không còn là cặp "Đúng rồi / Chưa đúng" xin duyệt bản đọc.
            var suggestionsJson = reply.Suggestions.Count > 0
                ? JsonSerializer.Serialize(reply.Suggestions)
                : null;
            await _conversationLog.AppendAsync(projectId, ba.Id, "assistant", reply.Message.Trim(), suggestionsJson,
                reply.MultiSelect, columnMapJson: columnMapJson, cancellationToken: cancellationToken);

            // Đây là lượt DUY NHẤT model nhìn thấy ảnh. Cất phần nó ghi lại được về từng hình để các lượt
            // chat sau dùng chữ thay ảnh. Structured output tắt ⇒ parsed null ⇒ thử đọc lại từ raw content
            // (model vẫn hay trả đúng JSON dù không được ép); vẫn không có ⇒ không cất gì, ảnh tiếp tục đi
            // kèm như trước — tốn token nhưng không mất nội dung, đó mới là thứ không được phép hỏng.
            var notes = parsed?.SourceNotes
                ?? LlmJson.TryDeserialize<BASourceAckReply>(callResult?.Content, requireKnownProperty: true)?.SourceNotes;
            // Lượt vừa rồi rốt cuộc đi ra KHÔNG kèm ảnh (endpoint chặn content ảnh, hoặc body quá lớn nên
            // LlmClient gửi lại bản text) ⇒ model chưa hề nhìn thấy tấm nào, mọi "mô tả hình" nó viết ra là
            // bịa. Khóa bản bịa đó vào VisionSummary là mất VĨNH VIỄN đường nhìn lại ảnh — thà để nguyên,
            // lượt sau ảnh vẫn được ưu tiên hạn mức.
            var attachedIds = callResult is { ImagesDropped: true }
                ? Array.Empty<Guid>()
                : sourceContents.FullyAttachedSourceIds;
            await StoreVisionSummariesAsync(attachedIds, sources, notes, cancellationToken);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (userTurnAppended && baId.HasValue)
                await _closeTurnWithFailure(projectId, baId.Value, new OperationCanceledException(Loc.T("BAChatService.AcknowledgeSourcesAsync.5")));
            throw;
        }
        catch (Exception ex)
        {
            // Bước phụ trợ — lỗi thì bỏ qua, không làm hỏng upload. Nhưng nếu lượt user đã được ghi thì
            // phải đóng lượt lại, nếu không hội thoại kẹt vĩnh viễn ở "BA đang soạn câu trả lời…".
            if (userTurnAppended && baId.HasValue)
                await _closeTurnWithFailure(projectId, baId.Value, ex);
            return false;
        }
    }

    /// <summary>
    /// Ba nhóm file của một lượt đọc tài liệu: file lượt này phải KỂ LẠI, bảng tính còn CHỜ CHỐT CỘT, và
    /// nguồn CŨ chỉ đính kèm để đối chiếu. Xem <see cref="BuildSourceAckScope"/> cho lý do phải tách.
    /// </summary>
    private sealed record SourceAckScope(
        List<string> JustSentFiles,
        List<string> PendingColumnFiles,
        List<string> EarlierFiles);

    /// <summary>
    /// PHẠM VI của lượt đọc file: file VỪA GỬI, tách khỏi các nguồn cũ. Lượt này nạp lại TOÀN BỘ nguồn của
    /// project và điều đó là cố ý — nguồn cũ là thứ duy nhất để ĐỐI CHIẾU, mà chỗ nối giữa file mới và file
    /// cũ thường là điểm chưa rõ đắt nhất của cả buổi. Nhưng "đính kèm để đối chiếu" khác hẳn "phải kể
    /// lại": không tách hai việc đó ra thì model — vốn thấy mọi nguồn nằm dưới cùng một câu "tôi vừa đính
    /// kèm" — kể lại cả những file người dùng đã xác nhận từ lượt trước, và họ phải đọc lại lần thứ hai
    /// đúng thứ mình vừa duyệt trước khi tới được phần nói về file vừa gửi.
    /// </summary>
    private static SourceAckScope BuildSourceAckScope(
        List<ProjectSourceFile> sources, IReadOnlyList<ChatAttachment>? attachments)
    {
        var justSentIds = attachments?.Select(a => a.Id).ToHashSet() ?? new HashSet<Guid>();
        var justSentFiles = sources.Where(s => justSentIds.Contains(s.Id)).Select(s => s.FileName).ToList();
        // Không biết lô nào vừa gửi (caller không truyền danh sách) ⇒ giữ nguyên hành vi cũ: coi mọi
        // nguồn là vừa gửi. Đoán bừa một tập con là nguy hiểm hơn hẳn việc kể lại thừa — file vừa gửi
        // mà rơi khỏi phạm vi kể lại thì lượt bắt lỗi đầu vào của chính nó biến mất.
        var scopedToNewFiles = justSentFiles.Count > 0;
        if (!scopedToNewFiles)
            justSentFiles = sources.Select(s => s.FileName).ToList();

        // File nào cần chốt bảng cột do CƠ CHẾ nói ra, không để model tự đoán: model nhìn thấy text của
        // MỌI nguồn trong project (kể cả file đã có bảng cột từ lần upload trước) nên nó không tự suy ra
        // được file nào đang chờ.
        var pendingColumnFiles = sources
            .Where(s => s.Kind == SourceFileKind.Spreadsheet && s.ExtractedText != null && s.ColumnMap == null)
            .Select(s => s.FileName)
            .ToList();

        // Nguồn CŨ mà lượt này không còn việc gì với nó. Bảng tính cũ chưa chốt cột KHÔNG nằm ở đây dù
        // nó cũng là nguồn cũ: bảng của nó được chốt ngay lượt này (BuildColumnMapRows lấy mọi file
        // ColumnMap == null), nên câu phạm vi cột của lượt vẫn phải được phép gọi tên nó.
        var earlierFiles = scopedToNewFiles
            ? sources
                .Where(s => !justSentIds.Contains(s.Id) && !pendingColumnFiles.Contains(s.FileName))
                .Select(s => s.FileName)
                .ToList()
            : new List<string>();

        return new SourceAckScope(justSentFiles, pendingColumnFiles, earlierFiles);
    }

    /// <summary>
    /// Lời gọi LLM của lượt đọc file. Nó có thể THROW trước cả khi tới model (ví dụ ApiKey rỗng làm
    /// <c>BuildClient</c> ném <see cref="ArgumentException"/>) chứ không chỉ trả <c>IsSuccess=false</c> —
    /// bắt riêng tại đây để lỗi nào cũng thành lượt ⚠️ hiển thị được, thay vì lọt xuống catch-all của
    /// <see cref="AcknowledgeSourcesAsync"/> và BA "mất tích" không dấu vết.
    /// </summary>
    private async Task<(LlmCallResult? CallResult, BASourceAckReply? Parsed, string? Error)> CallSourceAckAsync(
        Guid projectId, Agent ba, AiModel model, List<ChatMessage> messages, CancellationToken cancellationToken)
    {
        try
        {
            var (callResult, parsed) = await _llm.ChatStructuredAsync<BASourceAckReply>(
                model, messages, new ModelCallLogContext(projectId, ba, "BASourceAck"),
                cancellationToken: cancellationToken);
            return (callResult, parsed, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (null, null, ex.Message);
        }
    }

    /// <summary>
    /// Dựng bảng cột cho các nguồn BẢNG TÍNH chưa có bảng của project từ đề xuất của model. Rỗng khi không có
    /// gì để chốt — khi đó không có bảng nào được lưu và dữ liệu mẫu không bị lọc (đúng hành vi trước khi có
    /// bảng cột).
    ///
    /// <para>
    /// Bỏ qua file ĐÃ có bảng cột (<see cref="ProjectSourceFile.ColumnMap"/> khác null): lượt đọc file nạp
    /// lại TOÀN BỘ nguồn của project, nên không có bộ lọc này thì mỗi lần người dùng đính thêm một file mới
    /// là bảng của các file trước bị dựng — và ghi đè — lại theo một lời gọi model khác.
    /// </para>
    /// </summary>
    private static List<SourceColumnNote> BuildColumnMapRows(List<ProjectSourceFile> sources, List<SourceColumnNote>? proposed)
    {
        var rows = new List<SourceColumnNote>();
        if (proposed is not { Count: > 0 })
            return rows;

        var pending = sources
            .Where(s => s.Kind == SourceFileKind.Spreadsheet && s.ExtractedText != null && s.ColumnMap == null)
            .ToList();
        if (pending.Count == 0)
            return rows;

        // Chỉ có MỘT bảng tính đang chờ ⇒ mọi dòng đều thuộc về nó, bất kể model ghi fileName thế nào.
        // Không có nhánh này thì cả bảng bị vứt vì một chi tiết hình thức: model bỏ trống trường này khi
        // lượt chỉ có một file, hoặc chép tên "đẹp" mà người dùng gọi thay vì tên đã lưu (file upload được
        // gắn tiền tố chống trùng, nên "LearningPlan.xlsx" và "74a9af7d-LearningPlan.xlsx" là chuyện thường).
        // Nhiều file thì KHÔNG đoán: gán nhầm bảng còn tệ hơn không có bảng.
        if (pending.Count == 1)
        {
            foreach (var note in proposed.Where(n => n != null))
                note.FileName = pending[0].FileName;
        }

        foreach (var source in pending)
            rows.AddRange(SourceColumnMapBuilder.Build(source.FileName, proposed, SourceColumnMapBuilder.ReadColumnNames(source.ExtractedText)));

        return rows;
    }

    /// <summary>
    /// Ghi bảng cột vừa dựng vào <see cref="ProjectSourceFile.ColumnMap"/> của từng file. Danh sách nguồn của
    /// lượt đọc file được nạp AsNoTracking (chở cả ExtractedText dài) nên ở đây nạp lại đúng các file cần ghi.
    /// </summary>
    private async Task SaveColumnMapsAsync(Guid projectId, List<SourceColumnNote> rows, CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
            return;

        var byFile = rows
            .GroupBy(r => r.FileName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var files = await _db.ProjectSourceFiles
            .Where(s => s.ProjectId == projectId && s.Kind == SourceFileKind.Spreadsheet && s.ColumnMap == null)
            .ToListAsync(cancellationToken);
        foreach (var file in files)
            if (byFile.TryGetValue(file.FileName, out var fileRows))
                file.ColumnMap = JsonSerializer.Serialize(fileRows);

        await _db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Ngữ cảnh hội thoại cho lượt đọc file: tóm tắt + bản đồ bao phủ ĐÃ LƯU và các lượt chưa gộp vào tóm
    /// tắt. Không gọi LLM — xem <see cref="BASourceAckPrompt.ConversationContext"/>.
    /// </summary>
    private async Task<string> LoadAckConversationContextAsync(Project project, CancellationToken cancellationToken)
    {
        var turns = await _db.AgentConversations
            .AsNoTracking()
            .Where(c => c.ProjectId == project.Id)
            .OrderBy(c => c.CreatedAt)
            .ThenBy(c => c.Id)
            .Skip(project.SummarizedTurnCount)
            .ToListAsync(cancellationToken);

        return BASourceAckPrompt.ConversationContext(project.ConversationSummary, project.RequirementCoverageMap, turns);
    }

    /// <summary>
    /// Cất phần BA ghi lại được về nội dung các HÌNH vào <see cref="ProjectSourceFile.VisionSummary"/>, để từ
    /// lượt sau ảnh không phải upload lại nữa. Chỉ ghi cho các nguồn có TOÀN BỘ ảnh thực sự đã đi kèm lượt
    /// vừa rồi (<paramref name="fullyAttachedIds"/>): mô tả dựa trên nửa số hình rồi khóa lại là mất trắng
    /// nửa còn lại, thà tốn thêm một lượt ảnh.
    ///
    /// Ghép ghi chú về nguồn theo TÊN FILE — model chép lại tên từ dòng "[Nguồn: ...]" nên khớp thẳng được;
    /// nguồn không có ghi chú tương ứng thì để nguyên (ảnh vẫn đi kèm lượt sau) chứ KHÔNG lấy tạm ghi chú
    /// của file khác hay lấy phần message tóm tắt: một mô tả sai chỗ còn tệ hơn không có, vì nó khóa luôn
    /// đường nhìn lại ảnh.
    /// </summary>
    private async Task StoreVisionSummariesAsync(
        IReadOnlyList<Guid> fullyAttachedIds, List<ProjectSourceFile> sources,
        List<SourceVisionNote>? notes, CancellationToken cancellationToken)
    {
        if (fullyAttachedIds.Count == 0 || notes is not { Count: > 0 })
            return;

        var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var note in notes)
        {
            var name = note.FileName?.Trim();
            var text = note.Note?.Trim();
            if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(text))
                byName[name] = text;
        }

        // Chốt trước xem nguồn nào THẬT SỰ có ghi chú để ghi, rồi mới đụng DB: lượt đính ảnh nào cũng có
        // nguồn không được model ghi chú, và một vòng lặp hỏi DB từng id sẽ tốn đúng số roundtrip bằng số
        // nguồn đã đính (N+1) cho những dòng phần lớn bị bỏ qua ngay sau đó.
        var pending = new Dictionary<Guid, string>();
        foreach (var source in sources)
        {
            if (fullyAttachedIds.Contains(source.Id)
                && byName.TryGetValue(source.FileName.Trim(), out var summary))
                pending[source.Id] = summary;
        }

        if (pending.Count == 0)
            return;

        // sources đọc bằng AsNoTracking ⇒ cập nhật qua entity đang track, không attach bản no-tracking
        // (sẽ đụng cả ExtractedText dài). Một truy vấn cho cả lô thay vì từng id một.
        var pendingIds = pending.Keys.ToList();
        var tracked = await _db.ProjectSourceFiles
            .Where(s => pendingIds.Contains(s.Id))
            .ToListAsync(cancellationToken);

        var updated = 0;
        foreach (var row in tracked)
        {
            if (!string.IsNullOrWhiteSpace(row.VisionSummary))
                continue;

            row.VisionSummary = pending[row.Id];
            updated++;
        }

        if (updated > 0)
            await _db.SaveChangesAsync(cancellationToken);
    }
}
