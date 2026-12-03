using ICOGenerator.Domain;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Workflows;
using Xunit;

namespace ICOGenerator.Tests.Requirements;

// Vòng soạn tài liệu HỎNG (ca thật: "Chưa dựng được bản thiết kế màn hình nên chưa soạn tài liệu") từng để
// cổng rơi về "ready" — run Failed không phải "đang bay" cũng không phải "đã xong", còn lượt BA cuối vẫn là
// lời mời cũ. Màn hình bày HAI nút cho cùng một việc: "Thử lại" trong banner lỗi và "Write Requirement" ở
// bong bóng cổng ngay dưới, kèm câu "mình đã thu thập đủ thông tin…" đọc lên như BA vừa nói thêm một lượt.
// Luật giữ ở đây: hỏng mà hội thoại chưa có gì mới ⇒ cổng đóng ("failed"), "Thử lại" là đường duy nhất;
// người dùng nhắn thêm về dự án ⇒ cổng đi theo lượt BA mới như thường.
public class WriteRequirementGateFailedRunTests
{
    private static readonly DateTime T0 = new(2026, 12, 3, 5, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Resolve_ClosesTheGate_WhenTheLatestDraftRunFailedAndNothingIsNew()
    {
        var gate = WriteRequirementGate.Resolve(InvitedConversation(), new[] { Run(WorkflowRunStatus.Failed, 2, 3) },
            briefExists: false, tablePending: false);

        Assert.Equal(WriteRequirementGate.Failed, gate.Value);
        Assert.False(gate.IsOpen);
    }

    // Có thông tin mới sau lúc hỏng ⇒ soạn từ đầu mới đúng: cổng đi theo lượt BA mới (ở đây BA mời lại).
    [Fact]
    public void Resolve_FollowsTheNewTurn_WhenTheUserSaysSomethingAboutTheProjectAfterTheFailure()
    {
        var conversations = InvitedConversation();
        conversations.Add(Turn("user", "thêm: quản lý xem được báo cáo theo tháng", 5));
        conversations.Add(Turn("assistant", "", 6, verified: true));

        var gate = WriteRequirementGate.Resolve(conversations, new[] { Run(WorkflowRunStatus.Failed, 2, 3) },
            briefExists: false, tablePending: false);

        Assert.Equal(WriteRequirementGate.Ready, gate.Value);
    }

    // Một câu ngoài phạm vi không phải "có gì mới" — cổng vẫn đóng, như ở trạng thái "done".
    [Fact]
    public void Resolve_StaysFailed_WhenTheOnlyTurnsSinceTheFailureAreOffTopic()
    {
        var conversations = InvitedConversation();
        conversations.Add(Turn("user", "giá vàng hôm nay là bao nhiêu", 5, offTopic: true));
        conversations.Add(Turn("assistant", "Câu này nằm ngoài phạm vi…", 6, offTopic: true));

        var gate = WriteRequirementGate.Resolve(conversations, new[] { Run(WorkflowRunStatus.Failed, 2, 3) },
            briefExists: false, tablePending: false);

        Assert.Equal(WriteRequirementGate.Failed, gate.Value);
    }

    // Chỉ run MỚI NHẤT được xét: run hỏng cũ đã có run sau nối tiếp thì không còn treo.
    [Fact]
    public void Resolve_IgnoresAnOlderFailedRun_WhenALaterRunIsInFlight()
    {
        var runs = new[] { Run(WorkflowRunStatus.Failed, 2, 3), Run(WorkflowRunStatus.Running, 4, null) };

        var gate = WriteRequirementGate.Resolve(InvitedConversation(), runs, briefExists: false, tablePending: false);

        Assert.Equal(WriteRequirementGate.Running, gate.Value);
    }

    // Lượt mời không có bong bóng riêng ở "failed" (như "running"/"done"): banner lỗi ngay dưới là thứ người
    // dùng cần thấy, một lời mời bấm cái nút vừa bấm xong đọc lên như BA vừa nói thêm.
    [Fact]
    public void InviteTurnToHide_StillHidesTheInvite_WhenTheRunFailed()
    {
        var conversations = InvitedConversation();

        Assert.Same(conversations[^1], RequirementReadinessGate.InviteTurnToHide(conversations, tableGatePending: false));
    }

    // Câu lỗi nằm NGAY TRÊN nút "Thử lại" của banner — nó không được chỉ sang cái nút giờ đã không còn đó.
    [Fact]
    public void DesignFailureMessages_PointToTheRetryButton()
    {
        var resx = File.ReadAllText(FindRepoFile(Path.Combine("Localization", "Text.resx")));

        foreach (var key in new[] { "DesignPreparationService.DesignFailed", "DesignPreparationService.RedesignFailed" })
        {
            var start = resx.IndexOf($"<data name=\"{key}\"", StringComparison.Ordinal);
            Assert.True(start >= 0, key);
            var value = resx.Substring(start, resx.IndexOf("</data>", start, StringComparison.Ordinal) - start);
            Assert.Contains("\"Thử lại\"", value);
            Assert.DoesNotContain("Write Requirement", value);
        }
    }

    private static List<AgentConversation> InvitedConversation() => new()
    {
        Turn("user", "ok, soạn đi", 0),
        Turn("assistant", "", 1, verified: true),
    };

    private static AgentConversation Turn(string role, string message, int minute, bool verified = false, bool offTopic = false) => new()
    {
        Role = role,
        Message = message,
        ReadinessVerified = verified,
        OffTopic = offTopic,
        CreatedAt = T0.AddMinutes(minute)
    };

    private static WorkflowRun Run(WorkflowRunStatus status, int createdMinute, int? finishedMinute) => new()
    {
        Kind = WorkflowRunKind.RequirementDraft,
        Name = WorkflowOrchestrator.RequirementDraftRunName,
        Status = status,
        CreatedAt = T0.AddMinutes(createdMinute),
        FinishedAt = finishedMinute.HasValue ? T0.AddMinutes(finishedMinute.Value) : null
    };

    private static string FindRepoFile(string relativePath)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, relativePath);
            if (File.Exists(candidate))
                return candidate;
        }

        throw new FileNotFoundException("Không tìm thấy " + relativePath + " từ " + AppContext.BaseDirectory);
    }
}
