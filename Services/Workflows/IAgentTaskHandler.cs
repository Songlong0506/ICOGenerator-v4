using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Services.Notifications;

namespace ICOGenerator.Services.Workflows;

/// <summary>
/// Phần việc RIÊNG của một loại <see cref="AgentTask"/> sau khi <see cref="AgentTaskWorker"/> đã claim nó
/// (Queued → Running) và báo mốc "start". Handler làm việc của bước, ghi kết quả vào task, đẩy run sang
/// trạng thái kế (cổng duyệt / chu trình / hoàn tất), <c>SaveChangesAsync</c> rồi <c>GateProgress.Flush()</c>.
/// Handler được phép ném lỗi: worker bắt và đánh task Failed trong một scope mới.
/// <para>
/// Đăng ký <b>keyed</b> theo <see cref="ICOGenerator.Domain.Enums.AgentTaskType"/> ở
/// <c>AddWorkflowServices</c>; loại không có handler riêng chạy <c>AgentRunTaskHandler</c> (một lượt agent
/// theo prompt của bước — đường chung của mọi bước delivery).
/// </para>
/// </summary>
internal interface IAgentTaskHandler
{
    Task HandleAsync(AgentTaskContext context, CancellationToken cancellationToken);
}

/// <summary>
/// Những gì worker đã dựng cho một task: scope DI riêng của task (mọi service scoped mà handler resolve —
/// AgentRunService, PocTools, GitTools… — là cùng một instance), DbContext đang theo dõi task đã claim, và
/// bộ gom mốc đổi trạng thái run (<see cref="DeferredProgress"/>).
/// </summary>
internal sealed record AgentTaskContext(
    IServiceScope Scope,
    AppDbContext Db,
    AgentTask Task,
    INotificationService Notifier,
    DeferredProgress GateProgress);
