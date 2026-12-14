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
/// Nắn lượt model vừa trả của <see cref="BAChatService"/> thành lượt sẽ được LƯU: lượt trọng tài
/// (<see cref="InterviewJudge"/>) rồi các chốt chặn TẤT ĐỊNH (chip rỗng, chip phản bác, phanh chống hỏi lại,
/// luật hỏi-một-mình, cổng readiness, lượt xin file, chip tóm tắt, lượt câm) theo đúng thứ tự cũ.
/// </summary>
internal sealed class BAChatTurnShaper
{
    private readonly BAChatReplyParser _replyParser;
    private readonly InterviewJudge? _judge;

    public BAChatTurnShaper(BAChatReplyParser replyParser, InterviewJudge? judge)
    {
        _replyParser = replyParser;
        // null (test không cần phán quyết về nghĩa) ⇒ không có lượt trọng tài: các chốt chặn chỉ còn phần
        // tất định (khớp nguyên văn), đúng hành vi của một lời gọi trọng tài bị lỗi — xem InterviewJudge.
        _judge = judge;
    }

    /// <summary>
    /// Nắn lượt model vừa trả thành lượt sẽ được LƯU. Các chốt chặn TẤT ĐỊNH chạy nối tiếp theo ĐÚNG thứ
    /// tự dưới đây, và thứ tự là một phần của hành vi: chúng viết đè lên nhau, nên chốt chặn "lượt câm"
    /// phải chạy cuối — nó xét HÌNH DẠNG của lượt đã chốt chứ không xét ý định của model.
    /// </summary>
    internal async Task ShapeTurnAsync(
        BAChatTurnDraft draft, BAChatReply parsedReply,
        BAChatTurnContext turn, Agent ba, AiModel model, CancellationToken cancellationToken)
    {
        ApplyModelReply(draft, parsedReply);

        // LƯỢT TRỌNG TÀI — một lời gọi LLM ngắn đọc lượt vừa nắn và trả về các phán quyết về NGHĨA mà ba
        // chốt chặn dưới đây cần: câu nào là hỏi lại, chip nào không chở câu trả lời, bộ chip nào chỉ là
        // một cặp có/không, người dùng có vừa nhắc tới một file đang dùng không. Chạy MỘT lần, trước mọi chốt chặn, để cả ba cùng đọc một
        // phán quyết về đúng lượt model đã viết. Fail-open: lỗi ⇒ phán quyết rỗng ⇒ không ai động tay.
        var verdict = await JudgeTurnAsync(draft, turn, ba, model, cancellationToken);
        draft.JudgedAsFileRequest = verdict.AsksForFile;
        draft.UserMentionsSource = verdict.UserMentionsExistingSource;

        ApplyEmptyChipVerdict(draft, verdict);
        ApplyDissentChipVerdict(draft, verdict);
        var openedYesNo = InterviewQuestionRules.OpenGroupClosingYesNo(draft.Questions, verdict.YesNoChips);
        ApplyRepeatedQuestionBrake(draft, parsedReply, turn, verdict);
        if (openedYesNo)
            ApplyAskAloneRule(draft);
        ApplyReadinessGate(draft, turn);
        ApplySourceRequestTurn(draft, turn, verdict);
        ApplySummaryCheckChips(draft);

        // LƯỢT CÂM — chốt chặn cuối cùng của lượt chat, chạy SAU mọi nhánh trên vì nó xét HÌNH DẠNG của
        // lượt đã chốt chứ không xét ý định của model.
        //
        // Hai phanh tất định phía trên chỉ soi các lượt CÓ hỏi: lượt mà mọi câu hỏi đều là câu đã hỏi
        // (AskedQuestionHistory), và lượt mời bấm "Write Requirement" quá sớm (cổng readiness). Còn một
        // hình dạng thứ ba lọt qua cả hai — lượt KHÔNG hỏi gì cả. Người dùng không có chỗ nào để trả lời,
        // và vì lượt đó không chở câu hỏi nào nên phanh chống hỏi lại (so theo nội dung CÂU HỎI) cũng
        // không nhìn thấy nó.
        //
        // Ca thật (dự án JD Libary 5, các lượt 82/84/90): bản đồ kẹt [MỘT PHẦN] ở một dòng mà người dùng
        // ĐÃ trả lời, nên BA hết đường hợp lệ — prompt cấm hỏi lại điều vừa được trả lời, và cấm nhắc tới
        // nút khi bản đồ chưa đủ — rồi rơi vào "mình tiếp tục bước rà soát cuối", một bước không hề tồn
        // tại ở chế độ chat. Người dùng đáp "ok", "tiếp tục đi" và nhận lại đúng một lượt như thế: ba lượt
        // bị đốt, bản đồ không nhúc nhích, cuộc phỏng vấn đứng hẳn ở lượt cuối. Đây đúng là ca mà bản đồ
        // KHÔNG tự lành được: nó chỉ nhúc nhích khi có thông tin mới, mà lượt câm thì không hỏi được gì để
        // lấy thông tin mới.
        //
        // Thay bằng đúng bước kế tiếp tất định của đường lượt-trùng: bản đồ còn thiếu ⇒ câu chặn của cổng
        // (đường phát thứ tư của nó), bản đồ đã đủ ⇒ lời mời bấm nút. Cả hai đều là thứ người dùng trả
        // lời được. Xem BAChatTurnDraft.IsSilent cho ranh giới "thế nào là câm".
        if (draft.IsSilent)
        {
            var followUp = BuildFollowUpAfterRepeat(
                turn.Project, turn.CoverageUpdate.Questions, turn.Recent);
            draft.Reply = followUp.Message;
            draft.OpenEnded = followUp.OpenEnded;
            // Bước kế tất định có thể CHÍNH LÀ lời mời (bản đồ đã đủ) — cờ phải đi theo câu, nếu không
            // lượt này mời bấm một cái nút mà cổng không mở.
            draft.InvitesWriteRequirement = followUp.Invites;
        }
    }

    /// <summary>Lượt model trả về, đã chuẩn hoá — điểm xuất phát của mọi chốt chặn phía sau.</summary>
    private static void ApplyModelReply(BAChatTurnDraft draft, BAChatReply parsedReply)
    {
        // Lượt phải gửi lại mà bỏ ảnh có kèm một dòng dặn dò NỘI BỘ cho model; model yếu hay chép
        // nguyên văn dòng đó vào câu trả lời. Dọn trước khi nó thành một lượt hội thoại.
        // Model trả về message rỗng: KHÔNG mời bấm nút ở đây nữa. Câu dự phòng cũ ("…hoặc bấm
        // \"Write Requirement\" để tạo tài liệu.") mời bấm một cái nút mà cổng chưa chắc đã mở — từ khi cổng
        // đi theo cờ `ready` chứ không theo mặt chữ, một câu như thế là lời mời không có nút. Câu trung tính
        // này rơi thẳng vào chốt chặn LƯỢT CÂM ở cuối, và chỗ đó thay nó bằng đúng bước kế tất định: hỏi
        // nhóm còn thiếu, hoặc mời bấm nút KÈM cờ khi bản đồ đã đủ.
        //
        // Lượt `ready` thì message rỗng là ĐÚNG HÌNH DẠNG prompt dạy, không phải model quên: bong bóng lời
        // mời không bao giờ được vẽ (RequirementReadinessGate.InviteTurnToHide — thẻ #summaryGate nói thay
        // kèm cái nút), nên một đoạn tóm tắt/lời mời do model viết chỉ tốn token output. Điền một câu mời
        // CỐ ĐỊNH để lượt lưu xuống vẫn đọc đúng ở những chỗ còn hiện nó: transcript, bản xuất chat, và bong
        // bóng lịch sử khi người dùng nhắn tiếp sau lời mời. Cờ bị cổng readiness hạ ⇒ Replace đè câu này.
        draft.Reply = string.IsNullOrWhiteSpace(parsedReply.Message)
            ? parsedReply.Ready ? Loc.T("BAChatService.ApplyModelReply.2") : Loc.T("BAChatService.ApplyModelReply")
            : EndpointQuirks.StripInternalNotices(parsedReply.Message);

        // Lưu suggestions tách riêng (JSON) để UI render chip; chỉ set khi thực sự có gợi ý.
        if (parsedReply.Suggestions.Count > 0)
        {
            draft.SuggestionsJson = JsonSerializer.Serialize(parsedReply.Suggestions);
            draft.SuggestionsMultiSelect = parsedReply.MultiSelect;
        }

        // Normalize đã đảm bảo OpenEnded ⇒ Suggestions rỗng, nên hai nhánh này loại trừ nhau.
        draft.OpenEnded = parsedReply.OpenEnded;
        draft.SummaryCheck = parsedReply.SummaryCheck;

        // ĐỀ NGHỊ của model rằng đã đủ vốn để soạn tài liệu. Nhận vào đây, nhưng chỉ đứng được nếu qua
        // ApplyReadinessGate ngay bên dưới — model tự chấm mình thì không phải một cổng.
        draft.InvitesWriteRequirement = parsedReply.Ready;

        // Lượt hỏi GỘP (2–4 câu độc lập): Normalize đã đảm bảo hoặc có Questions, hoặc có
        // Suggestions — không bao giờ cả hai.
        draft.Questions = parsedReply.Questions;
    }

    /// <summary>
    /// Gọi lượt trọng tài cho lượt vừa nắn. Câu đem xét đánh số theo ĐÚNG thứ tự mà các chốt chặn đọc lại:
    /// lượt gộp thì mỗi phần tử của <c>draft.Questions</c> là một câu; lượt một câu thì cả <c>Reply</c> là
    /// câu số 1 (nội dung lượt CHỞ câu hỏi ở đường này), chip của lượt là chip của nó.
    /// <para>
    /// Lượt MỜI bấm "Write Requirement" không đem xét: nó không hỏi gì, và cổng readiness đã là chốt chặn
    /// của nó. Không còn gì để phán (không câu hỏi, cũng không còn cửa cho lượt xin file) ⇒ không gọi.
    /// </para>
    /// </summary>
    private async Task<TurnJudgeVerdict> JudgeTurnAsync(
        BAChatTurnDraft draft, BAChatTurnContext turn, Agent ba, AiModel model, CancellationToken cancellationToken)
    {
        if (_judge == null)
            return new TurnJudgeVerdict();

        var questions = new List<InterviewJudge.TurnQuestion>();
        if (draft.Questions.Count > 0)
        {
            questions.AddRange(draft.Questions.Select(q => new InterviewJudge.TurnQuestion(q.Question, q.Suggestions)));
        }
        else if (!draft.InvitesWriteRequirement && !string.IsNullOrWhiteSpace(draft.Reply))
        {
            questions.Add(new InterviewJudge.TurnQuestion(draft.Reply, ParseChips(draft.SuggestionsJson)));
        }

        if (questions.Count == 0 && !SourceRequestStillPossible(turn))
            return new TurnJudgeVerdict();

        var lastUserMessage = turn.LastUserIndex >= 0 ? turn.Recent[turn.LastUserIndex].Message : null;
        return await _judge.JudgeTurnAsync(
            turn.ProjectId, turn.AskedBefore, lastUserMessage, questions, draft.SummaryCheck, ba, model, cancellationToken);
    }

    private static List<string> ParseChips(string? suggestionsJson)
        => string.IsNullOrEmpty(suggestionsJson)
            ? new List<string>()
            : JsonSerializer.Deserialize<List<string>>(suggestionsJson) ?? new List<string>();

    /// <summary>
    /// CHIP RỖNG — "Khác", "Tự nhập", "Quy tắc khác", "Mình mô tả cụ thể hơn", "Other": chip mà toàn bộ nội
    /// dung chỉ là "không phải mấy cái kia" hoặc "để tôi tự nói". Nó nói ĐÚNG BẰNG ô "Ý khác" nằm ngay dưới
    /// mọi hàng chip, chỉ thiếu đúng phần đắt nhất: NỘI DUNG. Mà ở lượt một câu, bấm chip là GỬI NGAY — cú
    /// bấm đó gửi đi một lượt user rỗng ("Quy tắc khác", quy tắc gì thì không ai biết), trong khi bản đồ
    /// bao phủ vẫn tính là nhóm đó đã được hỏi VÀ đã trả lời.
    ///
    /// <para>
    /// Chip nào rỗng là do <see cref="InterviewJudge"/> phán. Ở đây từng là một phép dò HÌNH DẠNG trong
    /// <c>BAChatReplyParser</c> (đuôi "khác" + một danh từ mê-ta, hoặc ngôi thứ nhất + động từ diễn đạt) —
    /// sáu bảng cụm tiếng Việt, cố ý HẸP vì mỗi lần đoán sai là xoá một câu trả lời thật, nên vừa lọt lưới
    /// thường xuyên vừa hoàn toàn câm với mọi ngôn ngữ khác.
    /// </para>
    ///
    /// <para>
    /// Hai chốt giữ cho phép xoá này không quá tay, cả hai đều là HÌNH DẠNG nên ở lại trong code:
    /// chỉ xoá chip khớp NGUYÊN VĂN một chip đang có (trọng tài không được phép bịa ra chip để xoá), và
    /// xoá xong phải còn ≥ 2 chip. Bộ HAI chip mà prompt kê sẵn ở lượt xin chốt (["Đồng ý", "Tôi muốn
    /// khác"]) thì vế "khác" là một trong hai nhánh trả lời của chính câu hỏi; xoá nó đi là biến câu hỏi
    /// thành cái gật bắt buộc. Ở đúng bộ đó, việc mở ô nhập tại chỗ là của giao diện, theo nhãn
    /// <see cref="ApplyDissentChipVerdict"/> gắn.
    /// </para>
    /// </summary>
    private static void ApplyEmptyChipVerdict(BAChatTurnDraft draft, TurnJudgeVerdict verdict)
    {
        if (verdict.EmptyChips.Count == 0)
            return;

        if (draft.Questions.Count > 0)
        {
            for (var i = 0; i < draft.Questions.Count; i++)
            {
                var question = draft.Questions[i];
                var kept = DropEmptyChips(question.Suggestions, verdict, i + 1);
                if (kept == null)
                    continue;

                question.Suggestions = kept;
                question.MultiSelect = question.MultiSelect && kept.Count >= 2;
            }

            return;
        }

        var chips = DropEmptyChips(ParseChips(draft.SuggestionsJson), verdict, 1);
        if (chips != null)
            draft.SuggestionsJson = JsonSerializer.Serialize(chips);
    }

    /// <summary>
    /// CHIP BẤT ĐỒNG — "Tôi muốn khác", "Không, tính khác", "Chưa đúng": vế BÁC của một câu xin chốt, bấm
    /// vào mà gửi ngay thì đi một lượt "Không, tính khác" trần, BA phải hỏi lại "khác thế nào". Giao diện mở
    /// ô nhập tại chỗ cho chip mang nhãn này (requirements.js: isDissentChip) — nó không dò chữ nữa.
    ///
    /// <para>
    /// Chip nào bất đồng là câu hỏi về NGHĨA nên do <see cref="InterviewJudge"/> phán. Trước đây là một
    /// bảng cụm tiếng Việt trong requirements.js (DISSENT_CHIP_CUES + dò đuôi "khác") — câm với mọi ngôn
    /// ngữ khác. Chỉ hàng chip lượt-đơn đọc nhãn này: thẻ hỏi gộp luôn có sẵn ô "Ý khác" mở dưới mỗi câu.
    /// Trọng tài vắng ⇒ không nhãn ⇒ bấm là gửi ngay — sai lệch duy nhất là tốn một lượt hỏi lại, không
    /// có cú bấm nào bị chặn hay chip nào bị xoá. Danh sách là đề cử; lúc lưu chỉ giữ chip còn trên hàng
    /// (<see cref="BAChatTurnDraft.FinalDissentChips"/>).
    /// </para>
    /// </summary>
    private static void ApplyDissentChipVerdict(BAChatTurnDraft draft, TurnJudgeVerdict verdict)
    {
        if (draft.Questions.Count > 0)
            return;

        draft.DissentChips = verdict.DissentChips
            .Where(x => x.Question == 1)
            .SelectMany(x => x.Chips)
            .ToList();
    }

    /// <summary>Bộ chip sau khi bỏ chip rỗng của câu số <paramref name="number"/>; <c>null</c> = giữ nguyên.</summary>
    private static List<string>? DropEmptyChips(List<string> chips, TurnJudgeVerdict verdict, int number)
    {
        var empty = verdict.EmptyChips
            .Where(x => x.Question == number)
            .SelectMany(x => x.Chips)
            .Select(AskedQuestionHistory.Key)
            .Where(x => x.Length > 0)
            .ToHashSet(StringComparer.Ordinal);
        if (empty.Count == 0)
            return null;

        var kept = chips.Where(chip => !empty.Contains(AskedQuestionHistory.Key(chip))).ToList();
        return kept.Count >= 2 && kept.Count < chips.Count ? kept : null;
    }

    /// <summary>
    /// Câu ngoại lệ vừa bị <see cref="InterviewQuestionRules.OpenGroupClosingYesNo"/> đổi thành câu MỞ thì
    /// từ giây đó nó là câu ĐÀO — câu bắt buộc đứng một mình trong lượt. <c>BAChatReplyParser.Normalize</c>
    /// đã áp luật hỏi-một-mình lúc nhận lượt model, nhưng lúc đó câu này còn mang cặp chip có/không nên
    /// chưa bị tính; chạy lại đúng hàm ấy trên các câu còn lại của lượt để một luật không có hai bản.
    ///
    /// <para>
    /// Chạy SAU phanh chống hỏi lại, và thứ tự đó là bắt buộc: phanh đọc phán quyết theo SỐ THỨ TỰ câu,
    /// nên không bước nào trước nó được phép bỏ bớt câu. Phanh đã thay cả lượt bằng một câu dựng sẵn
    /// (không còn câu gộp nào) thì ở đây không còn gì để làm.
    /// </para>
    /// </summary>
    private void ApplyAskAloneRule(BAChatTurnDraft draft)
    {
        if (draft.Questions.Count < 2 || !draft.Questions.Any(InterviewQuestionRules.MustAskAlone))
            return;

        ApplyTrimmedQuestions(draft, _replyParser.Normalize(new BAChatReply
        {
            Message = draft.Reply,
            Questions = draft.Questions
        }));
    }

    /// <summary>Ghi một lượt gộp đã được chuẩn hoá lại (bớt câu) vào bản nháp — lượt còn câu để hỏi.</summary>
    private static void ApplyTrimmedQuestions(BAChatTurnDraft draft, BAChatReply trimmed)
    {
        draft.Reply = trimmed.Message;
        draft.SuggestionsJson = trimmed.Suggestions.Count > 0 ? JsonSerializer.Serialize(trimmed.Suggestions) : null;
        draft.SuggestionsMultiSelect = trimmed.MultiSelect && trimmed.Suggestions.Count > 0;
        draft.OpenEnded = trimmed.OpenEnded;
        // Lượt còn câu để hỏi ⇒ không phải lời mời, dù model có khai `ready` hay không.
        draft.InvitesWriteRequirement = false;
        draft.Questions = trimmed.Questions;
    }

    /// <summary>
    /// PHANH CHỐNG HỎI LẠI. Prompt đã cấm phát lại câu cũ, nhưng bản đồ bao phủ — thứ dẫn dắt lượt hỏi —
    /// chỉ có độ phân giải theo NHÓM: một dòng chưa đạt chuẩn [RÕ] (hoặc một lượt chắt lọc bản đồ hỏng,
    /// giữ nguyên bản cũ) là đủ để model phát lại cả cụm câu hỏi của lượt trước, kèm chip gợi ý chính là
    /// câu trả lời người dùng vừa gõ. Ở đây câu trùng bị LOẠI khỏi lượt trả lời trước khi nó kịp lên màn
    /// hình.
    ///
    /// <para>
    /// <b>"Hỏi lại" là xin lại thông tin người dùng ĐÃ đưa</b> — không phải đặt lại một câu đã từng đặt. Câu
    /// người dùng bỏ qua thì chưa có thông tin nào, nên hỏi lại nó (một lần) là đúng việc; chỉ khi họ đã lờ
    /// nó hai lần thì lần ba mới là giục. Phân biệt được hai ca đó cần đọc CÂU ĐÁP, và đó là việc của
    /// <see cref="InterviewJudge"/> (<paramref name="verdict"/>): nó nhận sổ theo lượt kèm câu người dùng đáp
    /// (<see cref="AskedQuestionHistory.CollectTurns"/>).
    /// </para>
    /// <para>
    /// Vì vậy phán quyết của trọng tài là NGUỒN DUY NHẤT khi nó có mặt
    /// (<see cref="TurnJudgeVerdict.RepeatsJudged"/>). Lưới khớp NGUYÊN VĂN
    /// (<see cref="AskedQuestionHistory.IsRepeat"/>) chỉ là đường lùi khi trọng tài vắng: nó biết câu đã được
    /// đặt chứ không biết câu đã được trả lời, nên để nó chạy song song là chặn đúng câu người dùng bỏ qua
    /// mà BA hỏi lại y nguyên. Sổ rỗng thì phán quyết bị bỏ qua — chưa hỏi câu nào thì không có gì để hỏi
    /// lại, và một con số trọng tài bịa ra không được phép xoá câu hỏi đầu tiên của buổi.
    /// </para>
    /// <para>
    /// Lời XIN FILE ĐANG ĐẾN HẠN (<see cref="IsDueFileRequest"/>) đứng ngoài phanh: nó không xin lại thông
    /// tin nào — nó xin chính cái file người dùng vừa nói là có — và nếu bị thay đi thì
    /// <see cref="ApplySourceRequestTurn"/> ngay sau cũng chỉ đặt lại một lời xin dựng sẵn, kém ngữ cảnh hơn
    /// câu model vừa viết.
    /// </para>
    /// </summary>
    private void ApplyRepeatedQuestionBrake(
        BAChatTurnDraft draft, BAChatReply parsedReply, BAChatTurnContext turn, TurnJudgeVerdict verdict)
    {
        var askedKeys = AskedQuestionHistory.Keys(AskedQuestionHistory.Questions(turn.AskedBefore));
        var judged = verdict.RepeatsJudged && askedKeys.Count > 0;
        var judgedRepeats = judged ? verdict.Repeats.ToHashSet() : new HashSet<int>();
        bool IsRepeat(string? question, int number) => judged
            ? judgedRepeats.Contains(number)
            : AskedQuestionHistory.IsRepeat(question, askedKeys);
        // Cụm tín hiệu tái mở nay nằm trong CÂU HỎI của nhóm, nên bản đồ phải được gắn câu hỏi vào thì
        // ReopenedGroups mới đọc ra được — xem CoverageMapParser.AttachQuestions.
        var reopenedGroups = AskedQuestionHistory.ReopenedGroups(CoverageMapParser.AttachQuestions(
            CoverageMapParser.Parse(turn.Project.RequirementCoverageMap), turn.CoverageUpdate.Questions));

        if (draft.Questions.Count > 0)
        {
            var kept = draft.Questions
                .Where((q, i) => AskedQuestionHistory.IsExempt(q, reopenedGroups) || !IsRepeat(q.Question, i + 1))
                .ToList();

            if (kept.Count == draft.Questions.Count)
                return;

            // Câu dẫn của lượt gộp thường tự đếm ("dưới đây là 4 câu xác nhận") nên bỏ bớt câu là
            // nó nói sai — thay bằng câu dẫn trung tính. Còn đúng một câu thì để Message rỗng cho
            // Normalize nâng chính câu hỏi lên làm nội dung lượt (đường một-câu).
            var trimmed = _replyParser.Normalize(new BAChatReply
            {
                Message = kept.Count >= 2 ? Loc.T("BAChatService.ApplyRepeatedQuestionBrake") : string.Empty,
                Questions = kept
            });

            if (kept.Count == 0)
            {
                // Không còn câu nào MỚI để hỏi: lượt này lẽ ra rỗng. Thay bằng bước kế tiếp TẤT
                // ĐỊNH suy từ bản đồ (hỏi đúng nhóm còn thiếu, hoặc mời bấm nút khi bản đồ đã đủ)
                // — im lặng hoặc để nguyên câu dẫn cụt đều tệ hơn. Câu đó không có chip, nên cờ
                // "câu mở" đi theo nó để ô nhập nhận vai chỗ trả lời. Chủ đề để cổng bám vào là
                // chính các câu vừa bị loại — `draft.Questions` ở đây còn là bản GỐC, phần gán bản
                // đã lọc nằm ở cuối nhánh.
                var blocked = string.Join(" ", draft.Questions.Select(q => q.Question));
                var followUp = BuildFollowUpAfterRepeat(
                    turn.Project, turn.CoverageUpdate.Questions, turn.Recent, blocked);
                draft.Replace(followUp.Message, followUp.OpenEnded, followUp.Invites);
            }
            else
            {
                ApplyTrimmedQuestions(draft, trimmed);
            }

            draft.Questions = trimmed.Questions;
            return;
        }

        // Lượt này có thật sự đang HỎI không — phép thử DÙNG CHUNG với phía ghi sổ
        // (AskedQuestionHistory.Collect), và bắt buộc phải dùng chung: hai phía lệch nhau thì cả một lớp
        // câu hỏi được ghi vào sổ mà không bao giờ bị soi lại. Xem AskedQuestionHistory.IsAskingTurn cho
        // ca thật. "Chỗ trả lời" ở phía này gồm cả cờ câu-mở, thứ không đọc lại được từ một lượt đã lưu.
        //
        // Lượt một câu là câu số 1 của phán quyết (xem JudgeTurnAsync). Trọng tài được cho biết lượt nào
        // là NHỊP TÓM TẮT KIỂM CHỨNG (cờ `summaryCheck` do model khai): nội dung của nhịp đó là đoạn tóm
        // tắt, còn câu xin gật ở cuối thì prompt bắt giống nhau ở mọi nhịp — ca thật (Locker management
        // 7): bản tóm tắt kết bằng "Anh/chị xác nhận cách hiểu này đúng chưa ạ?" từng bị coi là hỏi lại
        // câu chốt một kịch bản KHÁC từ ba lượt trước, và người dùng nhận về câu chặn dựng sẵn của cổng
        // thay cho bản tóm tắt. Phân biệt "xin gật cho một nội dung khác" với "hỏi lại" là việc của NGHĨA,
        // nên nó nằm ở turn-judge.v1.md chứ không còn là một bảng cụm xin gật ở đây.
        if (AskedQuestionHistory.IsAskingTurn(draft.Reply, parsedReply.Suggestions.Count > 0 || parsedReply.OpenEnded)
            && !draft.InvitesWriteRequirement
            && !IsDueFileRequest(draft, turn, verdict)
            && IsRepeat(draft.Reply, 1))
        {
            // Lượt hỏi MỘT câu, và chính câu đó đã hỏi rồi (Message chở câu hỏi ở đường này).
            var followUp = BuildFollowUpAfterRepeat(
                turn.Project, turn.CoverageUpdate.Questions, turn.Recent, draft.Reply);
            draft.Replace(followUp.Message, followUp.OpenEnded, followUp.Invites);
        }
    }

    /// <summary>
    /// Lượt MỜI bấm "Write Requirement" phải qua cổng readiness TẤT ĐỊNH ngay tại đây, trước khi người
    /// dùng nhìn thấy lời mời: ready suy thẳng từ bản đồ bao phủ (đã gộp tới lượt user mới nhất ở đầu lượt
    /// này) — cùng dữ liệu mà panel "Tiến độ khai thác" render, nên panel, lời mời và nút KHÔNG THỂ vênh
    /// nhau. Bản đồ chưa đủ (kể cả khi lượt gộp lỗi giữ bản cũ — fail-closed, lượt sau gộp bù) ⇒ thay lời
    /// mời bằng câu hỏi nêu đúng nhóm còn thiếu, nút vẫn mờ; đủ ⇒ giữ lời mời và bước sinh tài liệu KHÔNG
    /// xét lại trên cùng transcript (xem ProductBriefDraftService.GenerateOrUpdateDraftAsync). Một nguồn
    /// chân lý, một tiêu chuẩn.
    /// </summary>
    private static void ApplyReadinessGate(BAChatTurnDraft draft, BAChatTurnContext turn)
    {
        if (!draft.InvitesWriteRequirement)
            return;

        // CỜ NÓI "ĐỦ RỒI", NỘI DUNG LẠI ĐANG HỎI ⇒ TIN NỘI DUNG, HẠ CỜ. Đây là chốt chặn thay cho thứ mà
        // phép dò chuỗi cũ vô tình làm được: hồi đó cổng chỉ mở khi chính câu chữ mời bấm nút, nên một lượt
        // `ready: true` mà thật ra đang hỏi thì cổng vẫn đóng và câu hỏi vẫn lên màn hình. Nay cổng đi theo
        // cờ, nên nếu không có nhánh này thì đúng ca đó mở cổng — và vì lượt mời được cổng nói thay
        // (RequirementReadinessGate.InviteTurnToHide) nên câu hỏi ấy còn bị GIẤU luôn: người dùng mất
        // trắng một câu hỏi và chỉ thấy một cái nút.
        //
        // Phép thử là phép thử DÙNG CHUNG của phanh chống hỏi lại (dấu hỏi, hoặc có sẵn chỗ trả lời) — cùng
        // một định nghĩa "thế nào là đang hỏi" cho cả hai chốt chặn. Lời mời hợp lệ đi qua được: prompt bắt
        // lượt `ready` phải rỗng chip, rỗng thẻ hỏi, và câu mời thì không có dấu hỏi. Lượt mời lỡ kết bằng
        // dấu hỏi bị hạ cờ ⇒ cổng đóng thêm ĐÚNG một lượt, rồi bước kế tất định mở lại — chậm một nhịp,
        // không mất gì.
        if (AskedQuestionHistory.IsAskingTurn(
                draft.Reply,
                draft.SuggestionsJson != null || draft.OpenEnded || draft.Questions.Count > 0))
        {
            draft.InvitesWriteRequirement = false;
            return;
        }

        // `Recent` đi kèm để cổng không phát lại đúng câu chặn nó vừa phát: câu của cổng không có chip nên
        // phanh chống hỏi lại dùng chung không thấy nó — xem RequirementReadinessGate.
        var readiness = RequirementReadinessGate.Evaluate(
            turn.Project, turn.CoverageUpdate.Questions, turn.Recent);
        if (!readiness.Ready)
        {
            // Câu hỏi của gate xin một mẩu thông tin còn thiếu và không kèm chip nào ⇒ ô nhập là chỗ trả
            // lời DUY NHẤT: bỏ cờ multi của lời mời bị thay, bật cờ "câu mở" để khung chat mời người dùng
            // gõ, và cũng không giữ thẻ hỏi gộp — để lại thẻ cũ thì màn hình có hai lượt hỏi khác nhau
            // chồng lên nhau.
            draft.Replace(
                string.IsNullOrWhiteSpace(readiness.Message)
                    ? "Mình cần làm rõ thêm vài thông tin trước khi viết tài liệu. Bạn bổ sung giúp nhé."
                    : readiness.Message,
                readiness.OpenEnded);
            return;
        }

        // Lời mời ĐƯỢC GIỮ. Hai dòng dưới là dây an toàn cho chốt chặn "đang hỏi" ở đầu hàm: một lời mời
        // kèm thẻ hỏi là tự mâu thuẫn ("không còn gì để hỏi" + 3 câu hỏi), và một lời mời mở ô "kể tự do"
        // thì mời hai việc cùng lúc. Chốt chặn kia đã loại sạch cả hai hình dạng ấy, nên đây là no-op —
        // giữ lại để một lần sửa chốt chặn kia không âm thầm thả chúng lên màn hình.
        draft.Questions = new List<BAChatQuestion>();
        draft.OpenEnded = false;
    }

    /// <summary>
    /// LƯỢT XIN FILE — người dùng vừa nhắc tới một file/bảng tính họ đang dùng mà dự án chưa có tài liệu
    /// nguồn nào. Luật "xin file NGAY TẠI LƯỢT ĐÓ" nằm trong prompt từ lâu và vẫn trượt im lặng (ca thật:
    /// JD Libary 5, người dùng nhắc hai file excel ở lượt 3 và 5, BA không xin lần nào trong 26 lượt) —
    /// nên nó phải là một chốt chặn của code như mọi luật đắt khác.
    ///
    /// <para>
    /// Thay TRỌN lượt chứ không chèn thêm một câu: xin file là lời nhờ HÀNH ĐỘNG, người dùng đọc xong đi
    /// tìm file và mọi thứ khác trong lượt rơi mất — trong khi bản đồ bao phủ vẫn tính là đã hỏi. Câu hỏi
    /// model vừa viết không mất đi đâu: nhóm của nó chưa nhúc nhích nên nó quay lại ở lượt sau, lúc đó đọc
    /// được file rồi thì thường còn hỏi ngắn hơn.
    /// </para>
    ///
    /// <para>
    /// Bốn điều kiện, và cả bốn đều cần: chưa có nguồn nào (có rồi thì đây là đường đọc lại file), lượt user
    /// CUỐI thật sự nhắc tới một vật mang dữ liệu (phán quyết của lượt trọng tài — xem InterviewJudge), chưa
    /// có lời xin ĐÍCH DANH nào (giục lần hai là phí lượt), và lượt này không phải lượt bày BẢNG (bảng là chỗ
    /// trả lời duy nhất của nó).
    /// </para>
    ///
    /// <para>
    /// Vế "chưa có lời xin đích danh" đọc CỜ đã lưu — cặp (lượt user <see cref="AgentConversation.MentionsSource"/>
    /// → lượt BA <see cref="AgentConversation.SourceRequested"/>), xem <see cref="SourceRequestTurn.AnsweredMention"/>
    /// — chứ không dò lại chữ của các lượt cũ. Bản cũ quét cụm "📎"/"đính kèm"/"gửi giúp" trên mọi lượt BA
    /// trong cửa sổ, tức app đoán lại chính chuỗi <see cref="SourceRequestTurn.Message"/> mà nó tự phát ra:
    /// một lượt vô tình có chữ "đính kèm" là khoá vĩnh viễn đường này. Bản sau đó đọc riêng
    /// <c>SourceRequested</c> và hỏng đúng kiểu ấy theo đường khác: lời mời chung chung của lượt mở đầu (luôn
    /// có nút 📎) đốt mất suất trước khi người dùng kịp nói họ có file. Cờ được suy MỘT LẦN lúc ghi lượt —
    /// cùng khuôn với <c>readinessVerified</c>, và cùng lý do: suy từ bản CHỐT nên nó không thể vênh với thứ
    /// được lưu. Phạm vi xét vẫn là cửa sổ hội thoại như trước.
    /// </para>
    /// </summary>
    private static void ApplySourceRequestTurn(BAChatTurnDraft draft, BAChatTurnContext turn, TurnJudgeVerdict verdict)
    {
        if (SourceRequestStillPossible(turn)
            && verdict.UserMentionsExistingSource
            && !draft.AsksForFile)
        {
            draft.Replace(SourceRequestTurn.Message, openEnded: true);
        }
    }

    /// <summary>
    /// Lượt xin file còn cửa để bắn không — phần TẤT ĐỊNH của điều kiện (dự án chưa có tài liệu nguồn, có
    /// lượt người dùng để xét, và chưa có lời xin đích danh nào). Tách riêng vì lượt trọng tài cũng hỏi đúng
    /// câu này để biết có đáng gọi model chỉ vì nó hay không.
    /// </summary>
    private static bool SourceRequestStillPossible(BAChatTurnContext turn)
        => turn.Sources.Count == 0
           && turn.LastUserIndex >= 0
           && !SourceRequestTurn.AnsweredMention(turn.Recent);

    /// <summary>
    /// Lượt model vừa viết là ĐÚNG lời xin file mà <see cref="ApplySourceRequestTurn"/> đang chờ đặt vào:
    /// người dùng vừa nhắc tới một nguồn dữ liệu đang có, đường xin file còn cửa, và model tự xin rồi.
    /// </summary>
    private static bool IsDueFileRequest(BAChatTurnDraft draft, BAChatTurnContext turn, TurnJudgeVerdict verdict)
        => draft.AsksForFile && verdict.UserMentionsExistingSource && SourceRequestStillPossible(turn);

    /// <summary>
    /// NHỊP TÓM TẮT KIỂM CHỨNG mà quên chip — nhận ra qua cờ <c>summaryCheck</c> do CHÍNH MODEL khai
    /// (<see cref="Contracts.Requirements.BAChatReply.SummaryCheck"/>), không phải qua một bảng cụm từ.
    /// Prompt kê sẵn bộ hai chip cho lượt này (["Đúng rồi, tiếp tục",
    /// "Tôi muốn sửa lại"]) vì nó là câu ĐÓNG: người dùng chỉ cần gật hoặc đòi sửa. Thiếu chip thì họ phải
    /// gõ tay một câu xác nhận, và ca thật (JD Libary 5, lượt 20) cho thấy cái giá thật nằm ở chỗ khác:
    /// không có hai nhánh bày sẵn, model tự viết ra một câu hỏi độ ĐẦY ĐỦ ("anh/chị thấy đã đầy đủ chưa?")
    /// và nhận về "đầy đủ rồi" — một lời tuyên bố hoàn tất trong khi bản đồ còn hai nhóm [CHƯA HỎI]. Cùng
    /// luật với chip dự phòng của lượt kể lại file: lượt nào là câu đóng thì phải có nút để bấm.
    /// </summary>
    private static void ApplySummaryCheckChips(BAChatTurnDraft draft)
    {
        if (string.IsNullOrEmpty(draft.SuggestionsJson)
            && draft.Questions.Count == 0
            && draft.SummaryCheck)
        {
            // Vế "sửa" là vế BÁC — cơ chế tự soạn bộ chip nên biết chắc, không cần (và trọng tài cũng không
            // thấy được, vì bộ chip gắn sau lượt trọng tài).
            var chips = BAChatService.SummaryCheckSuggestions;
            draft.SetFallbackSuggestions(chips, new[] { chips[1] });
        }
    }

    /// <summary>
    /// Bước kế tiếp TẤT ĐỊNH khi mọi câu hỏi của lượt vừa rồi đều là câu đã hỏi: hỏi đúng nhóm mà bản đồ
    /// bao phủ còn ghi thiếu, hoặc — khi bản đồ đã đủ theo cùng cổng readiness dùng ở mọi nơi khác — mời
    /// bấm "Write Requirement". Không bao giờ trả về lượt rỗng: một lượt câm sau khi người dùng vừa trả
    /// lời còn khó hiểu hơn cả việc bị hỏi lại.
    /// </summary>
    private static (string Message, bool OpenEnded, bool Invites) BuildFollowUpAfterRepeat(
        Project project,
        IReadOnlyList<OpenQuestionEntry> openQuestions,
        IReadOnlyList<AgentConversation> turns,
        string? blockedQuestion = null)
    {
        // Đường này là chỗ câu chặn của cổng dễ lặp nhất: lượt của BA toàn câu đã hỏi thì lượt nào cũng rơi
        // vào đây, và nếu bản đồ chưa nhúc nhích thì cổng lại chọn đúng nhóm cũ. `turns` cho cổng đổi nhóm.
        //
        // `blockedQuestion` là câu BA vừa bị chặn — cổng dùng nó để phá thế hoà giữa các nhóm ĐỀU chưa
        // được hỏi, chọn nhóm gần chủ đề đang bàn dở nhất. Nó KHÔNG nới luật xoay vòng: câu vừa phát vẫn
        // lùi lại một vòng như cũ. Xem RequirementReadinessGate.TopicOverlap.
        var readiness = RequirementReadinessGate.Evaluate(project, openQuestions, turns, blockedQuestion);
        if (!readiness.Ready)
        {
            return (string.IsNullOrWhiteSpace(readiness.Message)
                ? Loc.T("BAChatService.BuildFollowUpAfterRepeat")
                : readiness.Message, readiness.OpenEnded, false);
        }

        // Bản đồ đã đủ ⇒ lời mời này đi qua đúng cổng mà nhánh dưới sẽ xét lại, nên không thể là lời mời
        // sớm. Không phải câu hỏi nên cũng không mở ô nhập: hành động duy nhất lúc này là bấm nút thật.
        return (Loc.T("BAChatService.BuildFollowUpAfterRepeat.2"),
            false, true);
    }
}
