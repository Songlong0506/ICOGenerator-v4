using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Workflows;
using ICOGenerator.Tests.Requirements;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ICOGenerator.Tests.Workflows;

public class LlmQuotaPauseTests
{
    private static readonly DateTimeOffset Now = new(2026, 7, 1, 13, 0, 0, TimeSpan.FromHours(7));

    [Theory]
    [InlineData("HTTP 429 (): You've hit your session limit · resets 2:30pm", 91)]
    [InlineData("429 Too Many Requests — resets at 1pm", 1)]
    [InlineData("HTTP 429: limit, resets 7:30am (UTC)", 91)]
    [InlineData("HTTP 429 Too Many Requests", 5)]
    [InlineData("Response status code does not indicate success: 429 (Too Many Requests).", 5)]
    [InlineData("API Error: 429 {\"type\":\"error\"}", 5)]
    [InlineData("{\"status\": 429}", 5)]
    public void Quota_WaitsUntilTheResetTime(string error, int minutes)
        => Assert.Equal(TimeSpan.FromMinutes(minutes), LlmQuotaPause.WaitFor(error, Now));

    // Task quay về hàng đợi (không Failed) để worker tự chạy tiếp; hết số lần đợi thì mới đi đường lỗi.
    [Fact]
    public async Task Worker_RequeuesTheTask_UntilThePauseBudgetRunsOut()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        AppDbContext NewDb() => new(options, new PassthroughApiKeyProtector());

        var project = new Project { Name = "P" };
        var run = new WorkflowRun { ProjectId = project.Id, Status = WorkflowRunStatus.Running };
        var task = new AgentTask { ProjectId = project.Id, WorkflowRunId = run.Id, Title = "t", Status = AgentTaskStatus.Running };
        await using (var db = NewDb())
        {
            await db.Database.EnsureCreatedAsync();
            db.AddRange(project, run, task);
            await db.SaveChangesAsync();
        }

        await using var services = new ServiceCollection().AddScoped(_ => NewDb()).BuildServiceProvider();
        var worker = new AgentTaskWorker(services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<AgentTaskWorker>.Instance, new WorkflowProgressReporter(), new ConfigurationBuilder().Build());
        var quota = new InvalidOperationException("HTTP 429 Too Many Requests");

        for (var i = 0; i < LlmQuotaPause.MaxPauses; i++)
        {
            Assert.True(await worker.TryPauseForQuotaAsync(task.Id, run.Id, quota));
            await using var db = NewDb();
            var stored = await db.AgentTasks.Include(t => t.WorkflowRun).SingleAsync();
            Assert.Equal(AgentTaskStatus.Queued, stored.Status);
            Assert.Equal(WorkflowRunStatus.Queued, stored.WorkflowRun.Status);
            stored.Status = AgentTaskStatus.Running;
            await db.SaveChangesAsync();
        }

        Assert.False(await worker.TryPauseForQuotaAsync(task.Id, run.Id, quota));
        Assert.False(await worker.TryPauseForQuotaAsync(task.Id, run.Id, new InvalidOperationException("HTTP 401")));
    }

    // Không phải hạn mức, hoặc hạn mức mở lại quá xa ⇒ báo lỗi như cũ thay vì treo im lặng.
    [Theory]
    [InlineData("HTTP 401 Unauthorized")]
    [InlineData("HTTP 429: weekly limit, resets 11am")]
    [InlineData("NullReferenceException at Foo.Bar() in Foo.cs:line 429")]
    [InlineData("Expected 429 rows but found 430")]
    [InlineData(null)]
    public void EverythingElse_FailsAsBefore(string? error) => Assert.Null(LlmQuotaPause.WaitFor(error, Now));

    // Lỗi hạn mức hay bị bọc trong lỗi của bước; còn stack trace thì không được đọc, kể cả khi nó mang chữ giống mã lỗi.
    [Fact]
    public void Exception_IsReadThroughItsMessages_NotItsStackTrace()
    {
        var wrapped = new InvalidOperationException("Bước hỏng", new HttpRequestException("HTTP 429 Too Many Requests"));
        Assert.Equal(TimeSpan.FromMinutes(5), LlmQuotaPause.WaitFor(wrapped, Now));

        Assert.Null(LlmQuotaPause.WaitFor(new StackTraceOnly(), Now));
    }

    private sealed class StackTraceOnly() : Exception("Object reference not set")
    {
        public override string StackTrace => "   at Api.TooManyRequests() in Api.cs:line 429";
    }
}
