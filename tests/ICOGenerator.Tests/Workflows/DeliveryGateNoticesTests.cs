using ICOGenerator.Services.Requirements.Spec;
using ICOGenerator.Services.Workflows;
using Xunit;

namespace ICOGenerator.Tests.Workflows;

public class DeliveryGateNoticesTests
{
    private static string Report(string build, string? runtime = null) =>
        $"## Kết quả cổng biên dịch\n\nBUILD: {build}\n\nTóm tắt build.\n"
        + (runtime == null ? "" : $"\n## Kết quả chạy thử ứng dụng\n\nRUNTIME: {runtime}\n\nTóm tắt chạy thử.\n");

    // "Chưa kiểm" không được trông giống "đã kiểm và đạt".
    [Theory]
    [InlineData("SKIPPED", null, "wait", "NOT been compiled")]
    [InlineData("FAIL", null, "fail", "fails its build")]
    [InlineData("PASS", "SKIPPED", "wait", "nobody has started")]
    [InlineData("PASS", "FAIL", "fail", "still breaks")]
    [InlineData("PASS", "PASS", "ok", "passed the acceptance")]
    public void BuildReport_BecomesOneNotice(string build, string? runtime, string level, string title)
    {
        var notice = Assert.Single(DeliveryGateNotices.ForBuildReport(Report(build, runtime)));

        Assert.Equal(level, notice.Level);
        Assert.Contains(title, notice.Title);
        Assert.Equal(runtime != null && build == "PASS" ? "Tóm tắt chạy thử." : "Tóm tắt build.", Assert.Single(notice.Items));
    }

    [Fact]
    public void NoReport_NoNotice() => Assert.Empty(DeliveryGateNotices.ForBuildReport(null));

    [Fact]
    public void BusinessAssumptions_ArePickedOut_FromBulletsAndTables()
    {
        const string markdown = """
            ## 10. Assumptions
            Dòng nhắc tới `[Business]` trong câu không phải một giả định.
            - [Business] Ca đêm vắt qua ngày lễ chỉ hưởng hệ số lễ cho phần giờ của ngày lễ
            - Bản demo không có màn đăng nhập
            * `[Business]` **Đơn bị từ chối thì gửi lại được một lần**
            | [Business] Trần tăng ca tính theo tháng dương lịch | lý do |
            """;

        Assert.Equal(
            ["Ca đêm vắt qua ngày lễ chỉ hưởng hệ số lễ cho phần giờ của ngày lễ",
             "Đơn bị từ chối thì gửi lại được một lần",
             "Trần tăng ca tính theo tháng dương lịch | lý do"],
            BusinessAssumptions.Extract(markdown));
        Assert.Single(DeliveryGateNotices.ForArchitecture(markdown));
        Assert.Empty(DeliveryGateNotices.ForArchitecture("- không gắn nhãn"));
    }
}
