using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Requirements.Coverage;
using Xunit;

namespace ICOGenerator.Tests.Requirements;

public class CoverageRejectPathGuardTests
{
    private static List<CoverageMapItem> Map(string mainFlow, string exceptions, string status = CoverageStatus.Clear) =>
    [
        new() { Key = CoverageGroupKey.MainFlow, Label = "Chức năng & luồng nghiệp vụ chính", Status = CoverageStatus.Clear, Known = [mainFlow] },
        new() { Key = CoverageGroupKey.Exceptions, Label = "Luồng ngoại lệ & trường hợp đặc biệt", Status = status, Known = [exceptions] }
    ];

    [Theory]
    [InlineData(CoverageStatus.Clear)]
    [InlineData(CoverageStatus.NotApplicable)]
    public void ApprovalWithoutRejectPath_ReopensTheExceptionsGroup(string status)
    {
        var items = Map("Tổ trưởng gửi đề xuất, quản lý duyệt.", "Có người vắng thì tìm người thay.", status);
        var questions = new List<OpenQuestionEntry>();

        CoverageRejectPathGuard.Apply(items, questions);
        CoverageRejectPathGuard.Apply(items, questions);

        var question = Assert.Single(questions); // hỏi một lần, không lặp
        Assert.Contains("từ chối", question.Text);
        Assert.Equal(CoverageStatus.Partial, items[1].Status);
    }

    [Theory]
    [InlineData("Quản lý duyệt đơn.", "Bị từ chối thì sửa rồi gửi lại.")]
    [InlineData("Quản lý duyệt đơn.", "Bước duyệt không có từ chối.")]
    [InlineData("Nhân viên ghi nhận, không cần ai duyệt.", "Nhập sai thì sửa lại.")]
    public void NothingToAsk_LeavesTheMapAlone(string mainFlow, string exceptions)
    {
        var items = Map(mainFlow, exceptions);
        var questions = new List<OpenQuestionEntry>();

        CoverageRejectPathGuard.Apply(items, questions);

        Assert.Empty(questions);
        Assert.Equal(CoverageStatus.Clear, items[1].Status);
    }

    // Người dùng vừa trả lời mà model chưa kịp ghi vào bản đồ: câu đã hỏi không được hỏi lại.
    [Fact]
    public void AlreadyAnsweredQuestion_IsNotAskedAgain()
    {
        var items = Map("Quản lý duyệt đơn.", "Nhập sai thì sửa lại.");
        var questions = new List<OpenQuestionEntry> { new() { Text = "đơn bị từ chối thì sao", Status = OpenQuestionEntry.Answered } };

        CoverageRejectPathGuard.Apply(items, questions);

        Assert.Single(questions);
    }
}
