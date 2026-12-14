namespace ICOGenerator.Services.Workflows;

/// <summary>
/// Bộ đệm cho các mốc tiến độ báo CHUYỂN TRẠNG THÁI của run ("completed" ở cổng duyệt, "error", …).
/// UI coi mấy mốc này là tín hiệu để đọc lại <c>/WorkflowStatus</c>; phát chúng TRƯỚC
/// <c>SaveChangesAsync</c> là một cuộc đua mà trình duyệt thường thua — nó đọc trúng trạng thái CŨ
/// (Running) trong khi worker chưa lưu xong. Ở cổng duyệt (WaitingForHuman) run KHÔNG terminal nên
/// SSE không đóng và cũng không còn event nào tới nữa: panel đứng im với badge "Running", banner cổng
/// không hiện, và thanh "đang gõ" treo mãi ở dòng cuối — đúng triệu chứng "tạo POC xong nhưng chat
/// treo ở 'Agent đã hoàn tất công việc.'". Gom lại rồi <see cref="Flush"/> sau khi lưu là hết đua.
/// Chỉ dùng trong luồng xử lý một task (không chia sẻ giữa các thread): <see cref="AgentTaskWorker"/> tạo một
/// bộ cho mỗi task và trao cho handler qua <see cref="AgentTaskContext"/>.
/// </summary>
internal sealed class DeferredProgress
{
    private readonly IWorkflowProgressReporter _reporter;
    private readonly Guid _runId;
    private readonly List<(string Kind, string Message, string? Detail)> _pending = new();

    public DeferredProgress(IWorkflowProgressReporter reporter, Guid runId)
    {
        _reporter = reporter;
        _runId = runId;
    }

    public void Report(string kind, string message, string? detail = null)
        => _pending.Add((kind, message, detail));

    /// <summary>Phát các mốc đã gom (gọi NGAY SAU khi trạng thái mới đã được lưu).</summary>
    public void Flush()
    {
        foreach (var (kind, message, detail) in _pending)
            _reporter.Report(_runId, kind, message, detail);

        _pending.Clear();
    }
}
