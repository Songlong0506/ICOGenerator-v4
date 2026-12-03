using ICOGenerator.Application.Quality;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Domain.Enums;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ICOGenerator.Tests.Quality;

// Tổng hợp chất lượng giao hàng trên AppDbContext thật (Sqlite): đếm kết quả run, rước việc (revision +
// bugfix), và độ tin cậy model — với lọc theo năm. Chi phí/token không thuộc trang này (xem Usage).
public class GetDeliveryQualityQueryTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;

    public GetDeliveryQualityQueryTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;
        using var db = NewDb();
        db.Database.EnsureCreated();
    }

    private static DateTime Utc(int year, int month, int day, int hour = 10, int minute = 0) =>
        new(year, month, day, hour, minute, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Aggregates_Outcomes_Rework_And_ModelReliability()
    {
        var p1 = Guid.NewGuid();
        var p2 = Guid.NewGuid();
        var runA = Guid.NewGuid(); // P1 Completed, 10'
        var runB = Guid.NewGuid(); // P1 Failed @ Implementation
        var runC = Guid.NewGuid(); // P1 WaitingForHuman (in progress)
        var runD = Guid.NewGuid(); // P2 Completed, 20'
        var runE = Guid.NewGuid(); // P1 Completed nhưng năm 2023 (bị loại)

        var modelId = Guid.NewGuid();
        var agentId = Guid.NewGuid();

        await using (var db = NewDb())
        {
            db.AiModels.Add(new AiModel { Id = modelId, ModelId = "m1", Endpoint = "http://x", ApiKey = "" });
            // AgentModelCallLog.AgentId là FK Restrict tới Agent — cần một agent thật để tham chiếu.
            db.Agents.Add(new Agent { Id = agentId, RoleKey = AgentRoleKey.Developer, AiModelId = modelId });
            db.Projects.AddRange(
                new Project { Id = p1, Name = "Alpha" },
                new Project { Id = p2, Name = "Beta" });

            db.WorkflowRuns.AddRange(
                new WorkflowRun { Id = runA, ProjectId = p1, Status = WorkflowRunStatus.Completed, CurrentStage = WorkflowStageKey.Completed, CreatedAt = Utc(2026, 3, 1), StartedAt = Utc(2026, 3, 1, 10, 0), FinishedAt = Utc(2026, 3, 1, 10, 10) },
                new WorkflowRun { Id = runB, ProjectId = p1, Status = WorkflowRunStatus.Failed, CurrentStage = WorkflowStageKey.Implementation, CreatedAt = Utc(2026, 3, 2) },
                new WorkflowRun { Id = runC, ProjectId = p1, Status = WorkflowRunStatus.WaitingForHuman, CurrentStage = WorkflowStageKey.CodeReview, CreatedAt = Utc(2026, 3, 3) },
                new WorkflowRun { Id = runD, ProjectId = p2, Status = WorkflowRunStatus.Completed, CurrentStage = WorkflowStageKey.Completed, CreatedAt = Utc(2026, 3, 4), StartedAt = Utc(2026, 3, 4, 10, 0), FinishedAt = Utc(2026, 3, 4, 10, 20) },
                new WorkflowRun { Id = runE, ProjectId = p1, Status = WorkflowRunStatus.Completed, CurrentStage = WorkflowStageKey.Completed, CreatedAt = Utc(2023, 5, 1) });

            // Tasks: runA có 1 revision + 2 bugfix; runD có 1 revision.
            db.AgentTasks.AddRange(
                new AgentTask { WorkflowRunId = runA, ProjectId = p1, Type = AgentTaskType.Implementation, Status = AgentTaskStatus.Completed, CreatedAt = Utc(2026, 3, 1) },
                new AgentTask { WorkflowRunId = runA, ProjectId = p1, Type = AgentTaskType.ArchitectureDesign, Status = AgentTaskStatus.Completed, RevisionFeedback = "thiếu ERD", CreatedAt = Utc(2026, 3, 1) },
                new AgentTask { WorkflowRunId = runA, ProjectId = p1, Type = AgentTaskType.BugFix, Status = AgentTaskStatus.Completed, CreatedAt = Utc(2026, 3, 1) },
                new AgentTask { WorkflowRunId = runA, ProjectId = p1, Type = AgentTaskType.BugFix, Status = AgentTaskStatus.Completed, CreatedAt = Utc(2026, 3, 1) },
                new AgentTask { WorkflowRunId = runB, ProjectId = p1, Type = AgentTaskType.Implementation, Status = AgentTaskStatus.Failed, CreatedAt = Utc(2026, 3, 2) },
                new AgentTask { WorkflowRunId = runD, ProjectId = p2, Type = AgentTaskType.CodeReview, Status = AgentTaskStatus.Completed, RevisionFeedback = "sửa tên biến", CreatedAt = Utc(2026, 3, 4) });

            // Call logs: 3 call thuộc run + 1 call chat BA (run null) — độ tin cậy model đếm cả bốn.
            db.AgentModelCallLogs.AddRange(
                new AgentModelCallLog { ProjectId = p1, AgentId = agentId, WorkflowRunId = runA, ModelId = "m1", PromptTokens = 1_000_000, CompletionTokens = 500_000, TotalTokens = 1_500_000, IsSuccess = true, DurationMs = 1000, CreatedAt = Utc(2026, 3, 1) },
                new AgentModelCallLog { ProjectId = p2, AgentId = agentId, WorkflowRunId = runD, ModelId = "m1", PromptTokens = 2_000_000, CompletionTokens = 0, TotalTokens = 2_000_000, IsSuccess = true, DurationMs = 2000, CreatedAt = Utc(2026, 3, 4) },
                new AgentModelCallLog { ProjectId = p1, AgentId = agentId, WorkflowRunId = runB, ModelId = "m1", PromptTokens = 0, CompletionTokens = 0, TotalTokens = 0, IsSuccess = false, DurationMs = 500, CreatedAt = Utc(2026, 3, 2) },
                new AgentModelCallLog { ProjectId = p1, AgentId = agentId, WorkflowRunId = null, ModelId = "m1", PromptTokens = 100_000, CompletionTokens = 0, TotalTokens = 100_000, IsSuccess = true, DurationMs = 300, CreatedAt = Utc(2026, 3, 5) });

            await db.SaveChangesAsync();
        }

        await using (var db = NewDb())
        {
            var vm = await new GetDeliveryQualityQuery(db).ExecuteAsync(2026);

            // Run 2023 bị loại → tổng 4.
            Assert.Equal(4, vm.TotalRuns);

            // Rework.
            Assert.Equal(2, vm.TotalRevisionRequests);
            Assert.Equal(2, vm.TotalBugFixRounds);
            Assert.Equal(2, vm.RunsNeedingRevision);   // A, D
            Assert.Equal(1, vm.RunsNeedingBugFix);      // A
            Assert.Equal(50.0, vm.ReworkRate);          // 2 / 4

            // Theo project.
            Assert.Equal(2, vm.Projects.Count);
            var alpha = vm.Projects.Single(p => p.ProjectName == "Alpha").Delivery!;
            Assert.Equal(3, alpha.Runs);       // A, B, C
            Assert.Equal(1, alpha.Completed);
            Assert.Equal(1, alpha.Failed);
            Assert.Equal(1, alpha.RevisionRequests);
            Assert.Equal(2, alpha.BugFixRounds);
            Assert.Equal("Alpha", vm.Projects[0].ProjectName); // sắp theo số run giảm dần
            var beta = vm.Projects.Single(p => p.ProjectName == "Beta").Delivery!;
            Assert.Equal(1, beta.RevisionRequests);

            // Độ tin cậy model: 4 call (gồm chat BA), 3 thành công ⇒ 75%.
            var m = Assert.Single(vm.Models);
            Assert.Equal(4, m.Calls);
            Assert.Equal(3, m.SuccessCount);
            Assert.Equal(75.0, m.SuccessRate);

            Assert.Contains(2026, vm.AvailableYears);
            Assert.Contains(2023, vm.AvailableYears);
        }
    }

    [Fact]
    public async Task EmptyDatabase_ReturnsZeros_NoThrow()
    {
        await using var db = NewDb();
        var vm = await new GetDeliveryQualityQuery(db).ExecuteAsync();

        Assert.Equal(0, vm.TotalRuns);
        Assert.Empty(vm.Projects);
        Assert.Empty(vm.Models);
        Assert.Null(vm.AvgBriefGenerationMinutes);
        Assert.Null(vm.AvgPocGenerationMinutes);
        Assert.Equal(0, vm.FunnelProjectCount);
        Assert.Null(vm.AvgFunnelUserTurns);
    }

    // Bảng theo project gộp khai thác yêu cầu + giao hàng: hàng là HỢP của project có run trong năm và
    // project tạo trong năm đã có hoạt động khai thác; còn thẻ trung bình chỉ lấy project tạo trong năm.
    [Fact]
    public async Task Project_Table_Merges_Elicitation_And_Delivery_Cohorts()
    {
        var modelId = Guid.NewGuid();
        var agentId = Guid.NewGuid();
        var gamma = Guid.NewGuid();   // tạo 2026, đang phỏng vấn, chưa có run
        var delta = Guid.NewGuid();   // tạo 2025, có run 2026
        var epsilon = Guid.NewGuid(); // tạo 2026, chưa làm gì ⇒ không có hàng
        var zeta = Guid.NewGuid();    // tạo 2025, có phỏng vấn nhưng không có run 2026 ⇒ không có hàng

        await using (var db = NewDb())
        {
            db.AiModels.Add(new AiModel { Id = modelId, ModelId = "m1", Endpoint = "http://x", ApiKey = "" });
            db.Agents.Add(new Agent { Id = agentId, RoleKey = AgentRoleKey.BusinessAnalyst, AiModelId = modelId });
            db.Projects.AddRange(
                new Project { Id = gamma, Name = "Gamma", CreatedAt = Utc(2026, 2, 1) },
                new Project { Id = delta, Name = "Delta", CreatedAt = Utc(2025, 11, 1) },
                new Project { Id = epsilon, Name = "Epsilon", CreatedAt = Utc(2026, 2, 2) },
                new Project { Id = zeta, Name = "Zeta", CreatedAt = Utc(2025, 6, 1) });

            AgentConversation Turn(Guid project, string role) =>
                new() { ProjectId = project, AgentId = agentId, Role = role, Message = "x" };
            db.AgentConversations.AddRange(
                Turn(gamma, "user"), Turn(gamma, "user"), Turn(gamma, "user"), Turn(gamma, "assistant"),
                Turn(delta, "user"), Turn(delta, "user"), Turn(delta, "user"), Turn(delta, "user"),
                Turn(zeta, "user"));

            db.WorkflowRuns.Add(new WorkflowRun { ProjectId = delta, Status = WorkflowRunStatus.Completed, CurrentStage = WorkflowStageKey.Completed, CreatedAt = Utc(2026, 1, 5) });
            await db.SaveChangesAsync();
        }

        await using (var db = NewDb())
        {
            var vm = await new GetDeliveryQualityQuery(db).ExecuteAsync(2026);

            Assert.Equal(new[] { "Delta", "Gamma" }, vm.Projects.Select(p => p.ProjectName)); // có run xếp trước

            var d = vm.Projects[0];
            Assert.Equal(4, d.Elicitation.UserTurns); // tạo năm trước vẫn hiện số khai thác của nó
            Assert.Equal(1, d.Delivery!.Runs);

            var g = vm.Projects[1];
            Assert.Equal(3, g.Elicitation.UserTurns); // lượt assistant không tính
            Assert.Null(g.Delivery);                  // chưa tới chặng giao hàng

            // Trung bình chỉ trên project tạo trong năm có hoạt động: Gamma.
            Assert.Equal(1, vm.FunnelProjectCount);
            Assert.Equal(3.0, vm.AvgFunnelUserTurns);
        }
    }

    // Thời gian sinh Brief/POC: trung bình trên từng lượt sinh của project tạo trong năm. Bỏ lượt "Write
    // Requirement" chỉ hỏi thêm (không ra tài liệu), lượt POC sửa theo revision, task chưa xong, và project năm khác.
    [Fact]
    public async Task Generation_Times_Average_Brief_And_Fresh_Poc_Builds()
    {
        var p = Guid.NewGuid();
        var old = Guid.NewGuid();
        var run = Guid.NewGuid();
        var oldRun = Guid.NewGuid();

        AgentTask Task(Guid project, Guid runId, AgentTaskType type, int minutes, string? output = null,
            string? revision = null, AgentTaskStatus status = AgentTaskStatus.Completed) => new()
        {
            WorkflowRunId = runId, ProjectId = project, Type = type, Status = status, Output = output,
            RevisionFeedback = revision, CreatedAt = Utc(2026, 4, 1),
            StartedAt = Utc(2026, 4, 1, 10, 0), FinishedAt = Utc(2026, 4, 1, 10, minutes)
        };

        await using (var db = NewDb())
        {
            db.Projects.AddRange(
                new Project { Id = p, Name = "P", CreatedAt = Utc(2026, 4, 1) },
                new Project { Id = old, Name = "Old", CreatedAt = Utc(2025, 4, 1) });
            db.WorkflowRuns.AddRange(
                new WorkflowRun { Id = run, ProjectId = p, Status = WorkflowRunStatus.Completed, CurrentStage = WorkflowStageKey.Completed, CreatedAt = Utc(2026, 4, 1) },
                new WorkflowRun { Id = oldRun, ProjectId = old, Status = WorkflowRunStatus.Completed, CurrentStage = WorkflowStageKey.Completed, CreatedAt = Utc(2026, 4, 1) });
            db.AgentTasks.AddRange(
                Task(p, run, AgentTaskType.RequirementAnalysis, 2),
                Task(p, run, AgentTaskType.RequirementAnalysis, 4),
                Task(p, run, AgentTaskType.RequirementAnalysis, 30, output: RequirementDraftMarkers.NeedsMoreInfo),
                Task(p, run, AgentTaskType.PocPreview, 10),
                Task(p, run, AgentTaskType.PocPreview, 50, revision: "đổi màu nút"),
                Task(p, run, AgentTaskType.PocPreview, 50, status: AgentTaskStatus.Failed),
                Task(old, oldRun, AgentTaskType.RequirementAnalysis, 40),
                Task(old, oldRun, AgentTaskType.PocPreview, 40));
            await db.SaveChangesAsync();
        }

        await using (var db = NewDb())
        {
            var vm = await new GetDeliveryQualityQuery(db).ExecuteAsync(2026);

            Assert.Equal(2, vm.BriefGenerations);
            Assert.Equal(3.0, vm.AvgBriefGenerationMinutes); // (2 + 4) / 2
            Assert.Equal(1, vm.PocGenerations);
            Assert.Equal(10.0, vm.AvgPocGenerationMinutes);
        }
    }

    private AppDbContext NewDb() => new(_options, new PassthroughApiKeyProtector());

    public void Dispose() => _connection.Dispose();
}
