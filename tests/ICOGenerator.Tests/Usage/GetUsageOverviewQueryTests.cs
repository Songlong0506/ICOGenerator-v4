using ICOGenerator.Application.Usage;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Organization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Xunit;

namespace ICOGenerator.Tests.Usage;

// Biểu đồ "Monthly cost" chia mỗi cột thành bốn vế chi phí (cache read / cache write / uncached input /
// output) cùng bốn phần với thanh Total Tokens. Bốn vế phải cộng đúng bằng Cost — con số tính bằng CostFor
// như mọi chỗ khác — để chiều cao cột, nhãn $ trên cột và tổng chi phí năm khớp nhau.
public class GetUsageOverviewQueryTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;

    public GetUsageOverviewQueryTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;
        using var db = NewDb();
        db.Database.EnsureCreated();
    }

    [Fact]
    public async Task Monthly_Cost_Is_Split_Into_Four_Parts_That_Sum_To_Cost()
    {
        var projectId = Guid.NewGuid();
        var agentId = Guid.NewGuid();
        var withCacheId = Guid.NewGuid();
        var noCachePriceId = Guid.NewGuid();

        await using (var db = NewDb())
        {
            db.AiModels.AddRange(
                // Có giá cache riêng: $3 input, $0.3 cached, $15 output (mỗi 1M).
                new AiModel { Id = withCacheId, ModelId = "m-cache", Endpoint = "http://x", ApiKey = "", InputPricePerMillionTokens = 3m, CachedInputPricePerMillionTokens = 0.3m, OutputPricePerMillionTokens = 15m },
                // Chưa khai giá cache ⇒ token cache tính theo giá input đầy đủ.
                new AiModel { Id = noCachePriceId, ModelId = "m-plain", Endpoint = "http://y", ApiKey = "", InputPricePerMillionTokens = 1m, OutputPricePerMillionTokens = 2m });
            db.Agents.Add(new Agent { Id = agentId, RoleKey = AgentRoleKey.Developer, AiModelId = withCacheId });
            db.Projects.Add(new Project { Id = projectId, Name = "Alpha" });

            var at = new DateTime(2026, 3, 10, 10, 0, 0, DateTimeKind.Utc);
            db.AgentModelCallLogs.AddRange(
                // prompt 1M = 600K cache read + 100K cache write + 300K uncached; output 200K.
                new AgentModelCallLog { ProjectId = projectId, AgentId = agentId, ModelId = "m-cache", PromptTokens = 1_000_000, CachedPromptTokens = 600_000, CacheWritePromptTokens = 100_000, CompletionTokens = 200_000, TotalTokens = 1_200_000, IsSuccess = true, CreatedAt = at },
                new AgentModelCallLog { ProjectId = projectId, AgentId = agentId, ModelId = "m-plain", PromptTokens = 500_000, CachedPromptTokens = 200_000, CompletionTokens = 100_000, TotalTokens = 600_000, IsSuccess = true, CreatedAt = at });
            await db.SaveChangesAsync();
        }

        await using var read = NewDb();
        var vm = await new GetUsageOverviewQuery(read, new OrgChartProvider(read, new MemoryCache(new MemoryCacheOptions())))
            .ExecuteAsync(2026);

        var march = vm.MonthlyUsage.Single(m => m.Month == 3);
        // m-cache: 0.6×0.3 = 0.18; m-plain: 0.2×1 (rơi về giá input) = 0.2.
        Assert.Equal(0.38m, march.CacheReadCost);
        // m-cache: 0.1×3 = 0.3 (ghi cache không phụ phí).
        Assert.Equal(0.3m, march.CacheWriteCost);
        // m-cache: 0.3×3 = 0.9; m-plain: 0.3×1 = 0.3.
        Assert.Equal(1.2m, march.UncachedInputCost);
        // m-cache: 0.2×15 = 3; m-plain: 0.1×2 = 0.2.
        Assert.Equal(3.2m, march.OutputCost);
        Assert.Equal(march.CacheReadCost + march.CacheWriteCost + march.UncachedInputCost + march.OutputCost, march.Cost);
        // Cùng con số với bảng By Model (CostFor trên từng model).
        Assert.Equal(vm.ModelUsage.Sum(m => m.Cost), march.Cost);
        Assert.Equal(100_000, march.CacheWritePromptTokens);
        Assert.Equal(march.Cost, vm.SelectedYearCost);
    }

    // Cùng ModelId khai trên hai endpoint khác giá: By Model tách thành hai dòng, mỗi dòng tính đúng giá của
    // endpoint mình. Log cũ chưa có endpoint đứng thành dòng riêng, giá lùi về bản khai trước của ModelId.
    [Fact]
    public async Task Same_Model_On_Two_Endpoints_Gets_One_Row_Per_Endpoint_With_Its_Own_Price()
    {
        var projectId = Guid.NewGuid();
        var agentId = Guid.NewGuid();
        var firstId = Guid.NewGuid();

        await using (var db = NewDb())
        {
            var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            db.AiModels.AddRange(
                new AiModel { Id = firstId, ModelId = "claude-x", Endpoint = "https://vertex.example/v1", ApiKey = "", InputPricePerMillionTokens = 3m, OutputPricePerMillionTokens = 15m, CreatedAt = t0 },
                new AiModel { Id = Guid.NewGuid(), ModelId = "claude-x", Endpoint = "https://gateway.example/v1", ApiKey = "", InputPricePerMillionTokens = 1m, OutputPricePerMillionTokens = 5m, CreatedAt = t0.AddDays(1) });
            db.Agents.Add(new Agent { Id = agentId, RoleKey = AgentRoleKey.Developer, AiModelId = firstId });
            db.Projects.Add(new Project { Id = projectId, Name = "Alpha" });

            var at = new DateTime(2026, 3, 10, 10, 0, 0, DateTimeKind.Utc);
            db.AgentModelCallLogs.AddRange(
                new AgentModelCallLog { ProjectId = projectId, AgentId = agentId, ModelId = "claude-x", Endpoint = "https://vertex.example/v1", PromptTokens = 1_000_000, CompletionTokens = 0, TotalTokens = 1_000_000, IsSuccess = true, CreatedAt = at },
                new AgentModelCallLog { ProjectId = projectId, AgentId = agentId, ModelId = "claude-x", Endpoint = "https://gateway.example/v1", PromptTokens = 1_000_000, CompletionTokens = 0, TotalTokens = 1_000_000, IsSuccess = true, CreatedAt = at },
                new AgentModelCallLog { ProjectId = projectId, AgentId = agentId, ModelId = "claude-x", Endpoint = "https://gateway.example/v1", PromptTokens = 1_000_000, CompletionTokens = 0, TotalTokens = 1_000_000, IsSuccess = true, CreatedAt = at },
                // Log cũ: chưa ghi endpoint.
                new AgentModelCallLog { ProjectId = projectId, AgentId = agentId, ModelId = "claude-x", PromptTokens = 1_000_000, CompletionTokens = 0, TotalTokens = 1_000_000, IsSuccess = true, CreatedAt = at });
            await db.SaveChangesAsync();
        }

        await using var read = NewDb();
        var vm = await new GetUsageOverviewQuery(read, new OrgChartProvider(read, new MemoryCache(new MemoryCacheOptions())))
            .ExecuteAsync(2026);

        Assert.Equal(3, vm.ModelUsage.Count);
        Assert.All(vm.ModelUsage, m => Assert.Equal("claude-x", m.ModelId));

        var vertex = vm.ModelUsage.Single(m => m.Endpoint == "https://vertex.example/v1");
        Assert.Equal(3m, vertex.Cost);
        Assert.Equal(3m, vertex.InputPricePerMillionTokens);

        var gateway = vm.ModelUsage.Single(m => m.Endpoint == "https://gateway.example/v1");
        Assert.Equal(2_000_000, gateway.TotalTokens);
        Assert.Equal(2m, gateway.Cost);
        Assert.Equal(1m, gateway.InputPricePerMillionTokens);

        var legacy = vm.ModelUsage.Single(m => m.Endpoint == null);
        Assert.Equal(3m, legacy.Cost); // lùi về bản khai trước (vertex, $3)

        // Tổng theo tháng và theo project dùng cùng đơn giá theo endpoint.
        Assert.Equal(8m, vm.MonthlyUsage.Single(m => m.Month == 3).Cost);
        Assert.Equal(8m, vm.ProjectUsage.Single().Cost);
    }

    private AppDbContext NewDb() => new(_options, new PassthroughApiKeyProtector());

    public void Dispose() => _connection.Dispose();
}
