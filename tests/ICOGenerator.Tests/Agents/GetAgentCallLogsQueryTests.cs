using ICOGenerator.Application.Agents;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using ICOGenerator.Application.AgentDashboard;

namespace ICOGenerator.Tests.Agents;

// Sắp xếp của popup AI Call Logs chạy ở server (bảng phân trang) — kiểm thứ tự xuyên trang trên EF Sqlite thật.
public class GetAgentCallLogsQueryTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly Guid _projectId = Guid.NewGuid();
    private Guid _agentId;

    public GetAgentCallLogsQueryTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;

        using var db = NewDb();
        db.Database.EnsureCreated();

        db.Projects.Add(new Project { Id = _projectId, Name = "P" });
        var model = new AiModel { ModelId = "m", Endpoint = "http://localhost", ApiKey = "" };
        db.AiModels.Add(model);
        var agent = new Agent { AiModelId = model.Id };
        db.Agents.Add(agent);
        _agentId = agent.Id;

        // (tokens, durationMs, phút) — log mới hơn có phút lớn hơn.
        var rows = new (int Tokens, long Ms, int Minute)[] { (500, 3000, 1), (100, 9000, 2), (900, 1000, 3), (300, 5000, 4) };
        var t0 = new DateTime(2026, 12, 1, 8, 0, 0);
        foreach (var r in rows)
        {
            db.AgentModelCallLogs.Add(new AgentModelCallLog
            {
                ProjectId = _projectId, AgentId = agent.Id,
                TotalTokens = r.Tokens, DurationMs = r.Ms, CreatedAt = t0.AddMinutes(r.Minute)
            });
        }
        db.SaveChanges();
    }

    private AppDbContext NewDb() => new(_options, new PassthroughApiKeyProtector());

    private async Task<long[]> Durations(string? sort, string? dir, int page = 1, int pageSize = 10)
    {
        await using var db = NewDb();
        var result = await new GetAgentCallLogsQuery(db).ExecuteAsync(
            _projectId, _agentId, page, pageSize, sort: sort, dir: dir);
        return result.Items.Select(x => x.DurationMs).ToArray();
    }

    [Fact]
    public async Task NoSort_NewestFirst()
        => Assert.Equal(new long[] { 5000, 1000, 9000, 3000 }, await Durations(null, null));

    [Fact]
    public async Task SortByTokens_DescThenAsc()
    {
        await using var db = NewDb();
        var query = new GetAgentCallLogsQuery(db);

        var desc = await query.ExecuteAsync(_projectId, _agentId, sort: "tokens", dir: "desc");
        Assert.Equal(new[] { 900, 500, 300, 100 }, desc.Items.Select(x => x.TotalTokens));

        var asc = await query.ExecuteAsync(_projectId, _agentId, sort: "tokens", dir: "asc");
        Assert.Equal(new[] { 100, 300, 500, 900 }, asc.Items.Select(x => x.TotalTokens));
    }

    [Fact]
    public async Task SortByDuration_AppliesAcrossPages()
    {
        // Trang 2 (cỡ 2) phải là hai lời gọi nhanh nhất của TOÀN bộ log, không phải của trang đang xem.
        Assert.Equal(new long[] { 9000, 5000 }, await Durations("duration", "desc", page: 1, pageSize: 2));
        Assert.Equal(new long[] { 3000, 1000 }, await Durations("duration", "desc", page: 2, pageSize: 2));
    }

    [Fact]
    public async Task UnknownSortColumn_FallsBackToNewestFirst()
        => Assert.Equal(new long[] { 5000, 1000, 9000, 3000 }, await Durations("RequestJson", "asc"));

    public void Dispose() => _connection.Dispose();
}
