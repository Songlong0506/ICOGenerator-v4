using ICOGenerator.Localization;
using System.Text;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Common;
using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Requirements.Chat;
using ICOGenerator.Services.Requirements.Documents;
using ICOGenerator.Services.Requirements.Ux;

namespace ICOGenerator.Application.Requirements;

public enum ReviseBriefResult { Ok, NoNotes, BaNotConfigured }

/// <summary>
/// Biến các ghi chú người dùng ghim trực tiếp lên bản xem trước Product Brief thành MỘT lượt phản hồi
/// trong hội thoại BA, rồi khởi động lại workflow soạn draft — bản Brief mới sẽ sửa đúng các đoạn được
/// chú. Đi qua hội thoại (thay vì sửa thẳng file) để giữ nguyên nguồn sự thật: Brief luôn sinh từ
/// transcript, và ghi chú cũng thành nguồn cho <see cref="ChecklistGapMemoryService"/> như mọi lượt khác.
/// Tái dùng đúng vòng "Write Requirement" hiện có — không thêm đường sinh tài liệu song song.
/// <para>
/// Mỗi ghi chú cũng được LƯU thành một dòng <see cref="PocComment"/> (<see cref="PocCommentTarget.Brief"/>)
/// đóng dấu "draft" — ApproveRequirementUseCase nâng lên V{n} cùng lúc với file. Trước đây chúng chỉ tan
/// vào transcript: sau khi Brief lên bản mới, không còn cách nào biết bản cũ từng bị chê gì, mà transcript
/// thì không phân biệt được lượt nào là ghi chú review với lượt chat thường.
/// </para>
/// </summary>
public class ReviseBriefFromNotesUseCase
{
    private readonly AppDbContext _db;
    private readonly BAConversationLog _conversationLog;
    private readonly BAAgentResolver _agentResolver;
    private readonly GenerateRequirementDraftUseCase _generateDraft;

    public ReviseBriefFromNotesUseCase(
        AppDbContext db,
        BAConversationLog conversationLog,
        BAAgentResolver agentResolver,
        GenerateRequirementDraftUseCase generateDraft)
    {
        _db = db;
        _conversationLog = conversationLog;
        _agentResolver = agentResolver;
        _generateDraft = generateDraft;
    }

    /// <param name="createdByUsername">Người gửi ghi chú — cột "người tạo" của bảng lịch sử.</param>
    public async Task<ReviseBriefResult> ExecuteAsync(
        Guid projectId, IReadOnlyList<BriefNote> notes, string? createdByUsername = null, CancellationToken cancellationToken = default)
    {
        var clean = (notes ?? Array.Empty<BriefNote>())
            .Where(n => !string.IsNullOrWhiteSpace(n.Note))
            .Take(30)
            .ToList();
        if (clean.Count == 0)
            return ReviseBriefResult.NoNotes;

        var ba = await _agentResolver.FindConfiguredAsync(cancellationToken);
        if (ba == null)
            return ReviseBriefResult.BaNotConfigured;

        var sb = new StringBuilder();
        sb.AppendLine(Loc.T("ReviseBriefFromNotesUseCase.ExecuteAsync"));
        foreach (var n in clean)
        {
            var quote = n.Quote.Trim();
            quote = TextClip.Ellipsize(quote, 200);
            if (quote.Length > 0)
                sb.AppendLine(Loc.T("ReviseBriefFromNotesUseCase.ExecuteAsync.2", quote, n.Note.Trim()));
            else
                sb.AppendLine($"- {n.Note.Trim()}");
        }
        sb.AppendLine(Loc.T("ReviseBriefFromNotesUseCase.ExecuteAsync.3"));

        // Dòng lịch sử — ghi TRƯỚC khi khởi động lại vòng soạn draft: vòng đó có thể chạy dài và ghi đè
        // bản Brief, còn ghi chú thì phải nằm lại kể cả khi lượt soạn hỏng giữa chừng. Đóng dấu "draft" vì
        // chúng nói về bản đang xem; ApproveRequirementUseCase nâng lên V{n} khi bản ấy được duyệt.
        foreach (var n in clean)
        {
            _db.PocComments.Add(new PocComment
            {
                ProjectId = projectId,
                Target = PocCommentTarget.Brief,
                BriefVersion = BriefVersionResolver.DraftVersion,
                Quote = Clip(n.Quote, 1000),
                Comment = Clip(n.Note, 4000),
                CreatedByUsername = createdByUsername,
                // Ghi chú Brief KHÔNG có đường nào khác: nó đi thẳng vào hội thoại BA để soạn lại tài liệu.
                Status = PocCommentStatus.RoutedToRequirement,
                Route = PocCommentRoute.Requirement
            });
        }
        await KeepScreenNotesForDesignAsync(projectId, clean, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);

        // Lượt user này đi vào transcript → workflow "Write Requirement" cho BA trả lời nó TRƯỚC (còn chỗ hở
        // thì BA hỏi trong khung chat và vòng soạn dừng), đủ rồi mới soạn lại Brief — xem
        // BAChatService.AnswerPendingUserTurnAsync.
        // ProjectNotFound: BAConversationLog ghi thẳng với ProjectId; project không tồn tại sẽ ném FK khi
        // SaveChanges. Kiểm tra rẻ hơn: để orchestrator/worker xử lý, nhưng ở đây coi ghi thành công là Ok.
        await _conversationLog.AppendAsync(projectId, ba.Id, "user", sb.ToString().TrimEnd(), cancellationToken: cancellationToken);
        await _generateDraft.ExecuteAsync(projectId);
        return ReviseBriefResult.Ok;
    }

    // Ghi chú nói về CÁCH TỔ CHỨC MÀN HÌNH ("Lab cần màn riêng", "trang việc của tôi, không phải bộ lọc")
    // cũng vào UxBlueprint.DesignNotes — đúng chỗ góp ý thiết kế từ POC Review đang nằm. Lý do: agent UI/UX
    // tổ chức màn từ một khối JSON (tác vụ, đối tượng, luồng) chứ không đọc hội thoại, nên lời yêu cầu ấy chỉ
    // còn là một câu trong transcript và bị gom ngược vào màn cũ (ca thật: Brief viết "trang riêng, không phải
    // bộ lọc" nhưng danh sách màn vẫn để nó làm tab của Claim List — Brief tự mâu thuẫn). Prompt UI/UX đã có
    // luật "designNotes: mọi chế độ PHẢI tôn trọng", và vòng soạn lại tự thiết kế lại vì hội thoại có lượt
    // mới. Lọc bằng từ vựng màn hình: ghi chú nội dung ("thiếu mốc 10 ngày") để lọt vào thì chỉ là nhiễu
    // sống mãi trong mọi lần thiết kế sau. Chưa có bản thiết kế thì thôi — lần thiết kế đầu đọc cả hội thoại.
    private async Task KeepScreenNotesForDesignAsync(Guid projectId, IReadOnlyList<BriefNote> notes, CancellationToken cancellationToken)
    {
        // Ghi chú bấm từ thẻ màn hình ở tab "Trực quan" là góp ý về đúng màn đó dù lời ghi chú không nhắc chữ
        // "màn"/"nút" — chép kèm tên màn để agent UI/UX biết nó nói về màn nào.
        var screenNotes = notes
            .Select(n => BriefNote.TryParseScreenCard(n.Quote, out var screen)
                ? $"{BriefNote.ScreenCardQuote(screen)}: {n.Note.Trim()}"
                : IsAboutScreens(n.Note) ? n.Note : null)
            .OfType<string>()
            .ToList();
        if (screenNotes.Count == 0)
            return;

        var project = await _db.Projects.FindAsync(new object[] { projectId }, cancellationToken);
        if (project == null || !UxBlueprintBuilder.IsDesigned(project.UxBlueprint))
            return;

        var blueprint = UxBlueprintBuilder.Parse(project.UxBlueprint);
        foreach (var note in screenNotes)
        {
            var text = Clip(note, 1000);
            if (!blueprint.DesignNotes.Any(d => d.Text == text))
                blueprint.DesignNotes.Add(new UxDesignNote { Text = text });
        }
        project.UxBlueprint = UxBlueprintBuilder.Serialize(blueprint);
    }

    internal static bool IsAboutScreens(string? note) =>
        !string.IsNullOrWhiteSpace(note) && ScreenVocabulary.IsMatch(note);

    private static readonly System.Text.RegularExpressions.Regex ScreenVocabulary = new(
        @"màn hình|\bmàn\b|\btrang\b|\btab\b|\bmenu\b|\bnút\b|bộ lọc|giao diện|\bscreen\b|\bpage\b|\bbutton\b|dashboard",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static string Clip(string? value, int maxLength) => TextClip.Clip(value?.Trim(), maxLength);
}
