using ICOGenerator.Domain.Enums;
using ICOGenerator.Extensions;
using ICOGenerator.Services.Workflows;
using ICOGenerator.Services.Workflows.TaskHandlers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Xunit;

namespace ICOGenerator.Tests.Workflows;

// AgentTaskWorker không còn nhánh if theo AgentTaskType: nó resolve handler KEYED theo task.Type từ scope của
// task, loại không có handler riêng đi AgentRunTaskHandler. Chỗ nối nằm ở AddWorkflowServices — sai một dòng
// đăng ký (thiếu key, nhầm loại) thì task RequirementAnalysis lặng lẽ chạy như một lượt agent theo prompt
// chung thay vì soạn Product Brief, và không test nào khác bắt được vì không test nào dựng worker. Test này
// dựng đúng DI của app (AddIcoGeneratorApplication) và đọc bảng định tuyến ra.
public class AgentTaskHandlerWiringTests
{
    [Fact]
    public void EachTaskType_ResolvesTheHandlerTheWorkerUsedToBranchTo()
    {
        using var provider = BuildAppServices();
        using var scope = provider.CreateScope();
        var services = scope.ServiceProvider;

        Assert.IsType<RequirementDraftTaskHandler>(services.GetKeyedService<IAgentTaskHandler>(AgentTaskType.RequirementAnalysis));
        Assert.IsType<AiDesignSpecTaskHandler>(services.GetKeyedService<IAgentTaskHandler>(AgentTaskType.AiDesignSpec));
        Assert.IsType<TechnicalDocsTaskHandler>(services.GetKeyedService<IAgentTaskHandler>(AgentTaskType.TechnicalDocs));

        // Mọi loại còn lại KHÔNG có handler riêng ⇒ worker rơi về đường chung.
        var special = new[] { AgentTaskType.RequirementAnalysis, AgentTaskType.AiDesignSpec, AgentTaskType.TechnicalDocs };
        foreach (var type in Enum.GetValues<AgentTaskType>().Except(special))
            Assert.Null(services.GetKeyedService<IAgentTaskHandler>(type));

        Assert.NotNull(services.GetRequiredService<AgentRunTaskHandler>());
    }

    private static ServiceProvider BuildAppServices()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:DefaultConnection"] = "" })
            .Build();
        var environment = new FakeEnv { ContentRootPath = AppContext.BaseDirectory };

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<IWebHostEnvironment>(environment);
        services.AddIcoGeneratorApplication(configuration, environment);
        return services.BuildServiceProvider();
    }

    private sealed class FakeEnv : IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = string.Empty;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ApplicationName { get; set; } = "ICOGenerator";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = string.Empty;
        public string EnvironmentName { get; set; } = "Production";
    }
}
