using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Requirements.Documents;
using Xunit;

namespace ICOGenerator.Tests.Requirements;

/// <summary>
/// Sau ghi chú Brief / phản hồi POC, vòng soạn chỉ dừng khi BA thật sự HỎI LẠI. Ca gốc: E2E "Bosch Connect" v2 + v3 — BA
/// đáp "Mình nhận hết các điểm và sẽ áp vào bản mô tả như sau: …" (không câu hỏi nào) nhưng quên bật cờ mời viết; vòng soạn
/// báo "Chưa đủ thông tin để viết", không nút nào hiện, ghi chú không bao giờ vào Brief.
/// </summary>
public sealed class BriefNotesReplyTests
{
    [Fact]
    public void AnAcknowledgementWithoutQuestions_DoesNotStopTheDraft()
    {
        var reply = new BAChatTurnResult
        {
            Reply = "Mình nhận hết các điểm và sẽ áp vào bản mô tả như sau:\n- Story: thanh Story nằm trên cùng, cạnh ô \"Bạn đang nghĩ gì?\".\n- Ghim bài: bài ghim ở đầu feed."
        };

        Assert.False(ProductBriefDraftService.AsksSomething(reply));
    }

    [Theory]
    [InlineData("Mình cần hỏi thêm: bài ghim hết hạn sau bao lâu?")]
    [InlineData("Một điểm cần rõ:\n**Ai được ghim bài?**")]
    public void AQuestionAtTheEndOfALine_StopsTheDraft(string text) =>
        Assert.True(ProductBriefDraftService.AsksSomething(new BAChatTurnResult { Reply = text }));

    [Fact]
    public void ChipsOrABatchOfQuestions_StopTheDraft()
    {
        Assert.True(ProductBriefDraftService.AsksSomething(new BAChatTurnResult { Reply = "Chọn một:", Suggestions = { "48 giờ", "72 giờ" } }));
        Assert.True(ProductBriefDraftService.AsksSomething(new BAChatTurnResult { Reply = "Mấy điểm:", Questions = { new BAChatQuestion() } }));
    }
}
