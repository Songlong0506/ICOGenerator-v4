using ICOGenerator.Data;
using ICOGenerator.Services.Requirements;
using Xunit;
using ICOGenerator.Services.Requirements.Chat;
using ICOGenerator.Services.Evals;

namespace ICOGenerator.Tests.Requirements;

// Mỗi chốt chặn TẤT ĐỊNH của lượt chat là một GIAO ƯỚC hai chiều với prompt, và không mối nối nào ở đây
// được compiler kiểm: code chặn, prompt phải NÓI ra rằng nó bị chặn. Thiếu vế prompt thì model cứ viết
// lại đúng hình dạng bị chặn ở mọi lượt, còn người dùng thì thấy lượt của BA "bị thay" mà không ai giải
// thích được vì sao — đúng kiểu hỏng im lặng mà cả tầng chốt chặn này sinh ra để dẹp.
//
// Các luật dưới đây đến từ bản rà soát buổi phỏng vấn dự án JD Libary 5.
public class InterviewGuardPromptRuleTests
{
    private const string ChatPromptKey = "BusinessAnalyst/requirement-chat.v4.md";
    private const string CoveragePromptKey = "BusinessAnalyst/requirement-coverage.v5.md";

    // Nhóm ngoại lệ: hỏi MỘT MÌNH, và cặp chip có/không bị xoá. Cả hai vế đều do
    // InterviewQuestionRules cưỡng chế, nên prompt phải kê cả hai.
    [Fact]
    public void ChatPrompt_SaysTheExceptionQuestionIsAskedAloneAndWithoutYesNoChips()
    {
        var prompt = ReadPrompt(ChatPromptKey);

        Assert.Contains("hỏi MỘT MÌNH", prompt, StringComparison.Ordinal);
        Assert.Contains("các câu đi kèm bị bỏ", prompt, StringComparison.Ordinal);
        Assert.Contains("Không có trường hợp đặc biệt", prompt, StringComparison.Ordinal);
    }

    // Nhóm báo cáo: cùng luật xoá chip, vì một tiếng "không cần" cũng đưa dòng thẳng tới [KHÔNG ÁP DỤNG].
    [Fact]
    public void ChatPrompt_SaysTheReportGroupCannotBeAskedWithAYesNoPair()
    {
        var prompt = ReadPrompt(ChatPromptKey);

        Assert.Contains("từng báo cáo một", prompt, StringComparison.Ordinal);
        Assert.Contains("bộ chip dạng có/không của nhóm này bị **xóa sạch**", prompt, StringComparison.Ordinal);
    }

    // Ca thật (dự án Locker management 4, lượt 36): luồng thu hồi khi nghỉ việc, bốn trạng thái tủ và sheet
    // SUMMARY đều đã có, BA vẫn hỏi câu mở "anh/chị cần xem những báo cáo nào, mỗi cái để làm gì?" — bắt
    // người dùng tự thiết kế hộ. Đã có căn cứ thì BA phải đề xuất sẵn để họ tích, nhưng mỗi chip phải bám một
    // căn cứ: chip bày sẵn rất dễ được tích, và mỗi cú tích là một màn hình đi thẳng vào phạm vi.
    [Fact]
    public void ChatPrompt_ProposesReportsToTick_InsteadOfAnOpenReportQuestion()
    {
        var prompt = ReadPrompt(ChatPromptKey);

        Assert.Contains("TỰ ĐỀ XUẤT danh sách báo cáo để người dùng tích chọn", prompt, StringComparison.Ordinal);
        // Ví dụ ❌ giữ đúng câu mở bị cấm; tên dự án của ca thật chỉ nằm ở comment phía trên, không nằm
        // trong prompt (xem BAChatPromptHygieneTests).
        Assert.Contains("mỗi báo cáo giúp theo dõi hay quyết định việc gì?", prompt, StringComparison.Ordinal);
        Assert.Contains("Mỗi đề xuất bám MỘT căn cứ đã có", prompt, StringComparison.Ordinal);
        Assert.Contains("Không đặt chip *\"Không cần báo cáo\"*", prompt, StringComparison.Ordinal);
        // Câu tồn đọng của distiller là tên phần thiếu — không có câu này thì khối đó kéo model về đúng
        // câu mở vừa bị cấm.
        Assert.Contains("ứng dụng cần những báo cáo nào, mỗi báo cáo để làm gì?\"* — đó là TÊN phần đang thiếu",
            prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void GoldenSet_ScoresTheReportProposalTurn()
    {
        var criteria = EvalScenariosSeedData.Build()
            .Where(s => s.PromptKey == ChatPromptKey)
            .Select(s => s.Criteria)
            .ToList();

        Assert.Contains(criteria, c =>
            c.Contains("TỰ ĐỀ XUẤT danh sách báo cáo", StringComparison.Ordinal)
            && c.Contains("multiSelect = true", StringComparison.Ordinal));
    }

    // Lượt xin file thay TRỌN lượt — model phải biết câu hỏi nó vừa viết đi đâu, nếu không nó sẽ viết lại
    // câu đó ở lượt sau kèm một lời xin file thứ hai.
    [Fact]
    public void ChatPrompt_SaysTheSourceRequestTurnTakesOverTheWholeTurn()
    {
        var prompt = ReadPrompt(ChatPromptKey);

        Assert.Contains("lượt trả lời của bạn bị thay bằng một lời xin file đứng một mình", prompt, StringComparison.Ordinal);
    }

    // openEnded không mua được quyền miễn trừ khỏi chốt chặn lượt câm.
    [Fact]
    public void ChatPrompt_SaysTheOpenEndedFlagIsNotAnAnswerSlot()
    {
        var prompt = ReadPrompt(ChatPromptKey);

        Assert.Contains("`openEnded: true` KHÔNG biến một lượt không hỏi gì thành lượt có chỗ trả lời", prompt, StringComparison.Ordinal);
        Assert.Contains("không có dấu hỏi", prompt, StringComparison.Ordinal);
    }

    // Bộ chip dự phòng của lượt tóm tắt là hằng số trong code; prompt phải kê ĐÚNG bộ đó, nếu không model
    // viết một bộ khác và màn hình có hai kiểu chip cho cùng một loại lượt.
    [Fact]
    public void ChatPrompt_ListsTheSameSummaryChipsTheCodeAttaches()
    {
        var prompt = ReadPrompt(ChatPromptKey);

        foreach (var chip in BAChatService.SummaryCheckSuggestions)
            Assert.Contains(chip, prompt, StringComparison.Ordinal);

        // …và cấm biến lượt tóm tắt thành câu hỏi về ĐỘ ĐẦY ĐỦ của buổi phỏng vấn.
        Assert.Contains("đã đầy đủ chưa", prompt, StringComparison.Ordinal);
    }

    // Bộ trường dữ liệu KHÔNG được chốt với người dùng — bước thiết kế sau buổi phỏng vấn tự dựng mô hình
    // dữ liệu. Bắt người dùng liệt kê cột là hỏi đúng thứ họ không có từ vựng để trả lời.
    [Fact]
    public void ChatPrompt_ForbidsAskingTheUserToEnumerateFields()
    {
        var prompt = ReadPrompt(ChatPromptKey);

        Assert.Contains("cần lưu những thông tin gì?", prompt, StringComparison.Ordinal);
        Assert.Contains("Bộ trường **KHÔNG được chốt với người dùng**", prompt, StringComparison.Ordinal);
    }

    // Câu hỏi rỗng nghĩa bị RequirementReadinessGate bỏ qua; distiller phải biết để không viết.
    [Fact]
    public void CoveragePrompt_ForbidsHollowGaps()
    {
        var prompt = ReadPrompt(CoveragePromptKey);

        Assert.Contains("các quy tắc khác (nếu có)", prompt, StringComparison.Ordinal);
        Assert.Contains("HỎI ĐƯỢC MỘT ĐIỀU CỤ THỂ", prompt, StringComparison.Ordinal);
    }

    // Cổng phát NGUYÊN VĂN `text` ra màn hình, nên một câu mô tả chỗ hụt ("Bảng thông báo … chưa được
    // chốt") là một lượt người dùng không có cách nào trả lời. Prompt phải nói thẳng luật ấy, kèm ca thật,
    // nếu không lần sửa sau chỉ còn thấy một chốt chặn mà không biết nó chặn cái gì.
    [Fact]
    public void CoveragePrompt_RequiresAQuestionNotAStateReport()
    {
        var prompt = ReadPrompt(CoveragePromptKey);

        Assert.Contains("là một CÂU HỎI, không phải một câu tường thuật trạng thái", prompt, StringComparison.Ordinal);
        Assert.Contains("Bảng thông báo theo sự kiện chưa được chốt", prompt, StringComparison.Ordinal);
    }

    // Nhóm không-hỏi «Thông báo / nhắc nhở»: BA bị cấm hỏi lẻ nó, nên một câu hỏi gắn vào đó không có đường nào được
    // trả lời. Ma trận quyền cũng không được hỏi (bảng phân quyền do BA soạn ở bước "Write Requirement"). Luật này có chốt chặn tất định (CoverageQuestionGuard) nhưng vẫn phải nằm trong prompt —
    // distiller viết ra một ô sẽ bị xoá là mất trắng một lượt khai thác.
    [Fact]
    public void CoveragePrompt_KeepsTheTableDecidedGroupsQuestionless()
    {
        var prompt = ReadPrompt(CoveragePromptKey);

        Assert.Contains("Nhóm không-hỏi «Thông báo / nhắc nhở» KHÔNG có câu hỏi nào", prompt, StringComparison.Ordinal);
        Assert.Contains("KHÔNG có câu hỏi kiểu ma trận quyền", prompt, StringComparison.Ordinal);
    }

    // Danh sách câu hỏi ra đời CÙNG bản đồ trong lượt này, nên prompt phải dạy ba luật giữ nó sống: chỉ xuất
    // BẢN VÁ (mục không nhắc tới được giữ nguyên — chép lại cả danh sách ở mọi lượt là thứ đẩy output qua
    // mốc timeout của gateway, xem CoveragePatch), mục cũ trỏ bằng số #n chứ không viết lại thành mục mới,
    // và mục đã được trả lời thì ĐÁNH DẤU chứ không xoá (xoá là mời chính lượt sau dựng lại đúng câu ấy).
    [Fact]
    public void CoveragePrompt_TellsTheDistillerHowToCarryTheQuestionListForward()
    {
        var prompt = ReadPrompt(CoveragePromptKey);

        Assert.Contains("## `questions` — danh sách câu hỏi của cuộc phỏng vấn", prompt, StringComparison.Ordinal);
        Assert.Contains("Đây là BẢN VÁ — chỉ xuất mục MỚI và mục cũ CÓ THAY ĐỔI", prompt, StringComparison.Ordinal);
        Assert.Contains("trỏ bằng đúng số `#n` của nó", prompt, StringComparison.Ordinal);
        Assert.Contains("Được trả lời rồi thì ĐÁNH DẤU, đừng xoá", prompt, StringComparison.Ordinal);
    }

    // Bản đồ cũng là bản vá: dòng đổi xuất NGUYÊN dòng (hệ thống thay cả dòng, nên xuất mỗi phần tử mới là
    // xoá phần tử cũ), dòng không đổi thì không xuất, trừ lượt đầu tiên.
    [Fact]
    public void CoveragePrompt_AsksForAPatch_NotASnapshot()
    {
        var prompt = ReadPrompt(CoveragePromptKey);

        Assert.Contains("Chỉ xuất phần ĐỔI — không chép lại phần không đổi", prompt, StringComparison.Ordinal);
        Assert.Contains("Dòng nào đổi thì xuất NGUYÊN dòng đó", prompt, StringComparison.Ordinal);
        Assert.Contains("xuất **đủ 11 dòng**", prompt, StringComparison.Ordinal);
    }

    // Một nhóm được phép có NHIỀU câu hỏi — ô `nextQuestion` cũ chỉ chứa được một, nên prompt phải dặn gộp
    // chúng lại, đúng hình dạng câu hỏi kép mà requirement-chat.v4.md cấm ở phía chat.
    [Fact]
    public void CoveragePrompt_AllowsManyQuestionsPerGroup()
    {
        var prompt = ReadPrompt(CoveragePromptKey);

        Assert.Contains("Một nhóm được phép có NHIỀU câu hỏi", prompt, StringComparison.Ordinal);
    }

    private static string ReadPrompt(string promptKey)
    {
        var relative = promptKey.Replace('/', Path.DirectorySeparatorChar);

        var fromBin = Path.Combine(AppContext.BaseDirectory, "Prompts", relative);
        if (File.Exists(fromBin))
            return File.ReadAllText(fromBin);

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "Prompts", relative);
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
        }

        throw new FileNotFoundException("Không tìm thấy prompt " + promptKey + " từ " + AppContext.BaseDirectory);
    }
}
