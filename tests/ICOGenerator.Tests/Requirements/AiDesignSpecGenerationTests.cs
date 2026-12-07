using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Artifacts;
using ICOGenerator.Services.Llm;
using ICOGenerator.Services.Organization;
using ICOGenerator.Services.Prompts;
using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Requirements.Templates;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ICOGenerator.Tests.Requirements;

// Bước sinh AI Design Spec (Approve) KHÔNG BAO GIỜ tự dựng một bản spec thay cho model. Ca thật JD Library:
// spec V2/V3 là khung dự phòng (chép lại Product Brief + "Cần làm rõ") vì câu trả lời bị bọc sai, được duyệt
// và dựng POC mà không có gì báo — trong khi spec thật nằm ngay trong phản hồi. Các test chốt ba tầng:
// (1) phản hồi bọc sai được CỨU, không hỏi lại; (2) không đọc được thì hỏi lại đúng MỘT lần, kèm lời nhắc
// định dạng; (3) vẫn không đọc được thì NÉM — không có tài liệu spec nào được ghi.
public class AiDesignSpecGenerationTests : IDisposable
{
    private const string Version = "V1";
    private const string Brief = "# JD Library\n## Sản phẩm này là gì?\nQuản lý JD của nhà máy.";

    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly string _workspaceRoot;
    private readonly Guid _projectId = Guid.NewGuid();
    private readonly ProjectArtifactCatalog _catalog = new();

    public AiDesignSpecGenerationTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;
        _workspaceRoot = Path.Combine(Path.GetTempPath(), "ico-spec-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workspaceRoot);

        using var db = NewDb();
        db.Database.EnsureCreated();
        var model = new AiModel { Id = Guid.NewGuid(), ModelId = "test" };
        db.AiModels.Add(model);
        db.Agents.Add(new Agent { Id = Guid.NewGuid(), AiModelId = model.Id, RoleKey = AgentRoleKey.BusinessAnalyst });
        db.Projects.Add(new Project { Id = _projectId, Name = "JD Library" });
        db.ProjectDocuments.Add(new ProjectDocument
        {
            ProjectId = _projectId,
            FileName = _catalog.ProductBrief.FileName,
            VersionName = Version,
            Content = Brief
        });
        db.SaveChanges();
    }

    [Fact]
    public async Task LeakedParameterTag_IsSalvaged_WithoutRetry()
    {
        // Hình dạng thật (JD Library V2, rút gọn): JSON hợp lệ, object lồng bị viết thành chuỗi mở đầu
        // bằng thẻ tham số của lời gọi tool.
        var llm = new ScriptedLlm(
            """{"assistantMessage": "Đã tạo.", "aiDesignSpec": "\n<parameter name=\"content\"># AI Design Spec\n\n## 6. Screens To Generate\n### 6.1. JD List"}""");

        var spec = await GenerateAsync(llm);

        Assert.StartsWith("# AI Design Spec", spec);
        Assert.Contains("### 6.1. JD List", spec);
        Assert.DoesNotContain("<parameter", spec);
        Assert.Equal(new[] { "BAAiDesignSpec" }, llm.Purposes);
        Assert.Contains("### 6.1. JD List", await SavedSpecAsync());
    }

    [Fact]
    public async Task RewrittenAnswerAfterBrokenOne_IsUsed()
    {
        // Hình dạng thật (JD Library V3, rút gọn): spec đổ thô sau thẻ làm hỏng object đầu, rồi model viết
        // lại trọn câu trả lời thành object hợp lệ ở dòng mới.
        var llm = new ScriptedLlm(
            "{\"assistantMessage\": \"Đã tạo.\", \"aiDesignSpec\": \n<parameter name=\"content\"># AI Design Spec\n\n## 1. Project Goal\nJD \"Library\"\n}\n"
            + """{"assistantMessage": "Đã tạo.", "aiDesignSpec": {"content": "# AI Design Spec\n\n## 1. Project Goal\nJD Library bản viết lại"}}""");

        var spec = await GenerateAsync(llm);

        Assert.Contains("JD Library bản viết lại", spec);
        Assert.Equal(new[] { "BAAiDesignSpec" }, llm.Purposes);
    }

    [Fact]
    public async Task LegacyNestedShape_FromStructuredOutput_IsReadFromText()
    {
        // Prompt cũ (ghi đè qua Prompt Studio) vẫn tả dạng lồng: structured output ra một object có
        // assistantMessage nhưng nội dung rỗng — không được coi là thành công rồi lưu spec rỗng.
        var llm = new ScriptedLlm("""{"assistantMessage": "Đã tạo.", "aiDesignSpec": {"content": "# AI Design Spec\n## 8. Business Rules"}}""")
        {
            StructuredValue = new BAAiDesignSpecResult { AssistantMessage = "Đã tạo." }
        };

        var spec = await GenerateAsync(llm);

        Assert.Contains("## 8. Business Rules", spec);
        Assert.Equal(new[] { "BAAiDesignSpec" }, llm.Purposes);
    }

    [Fact]
    public async Task UnreadableAnswer_RetriesOnce_WithFormatReminder()
    {
        var llm = new ScriptedLlm(
            "Dưới đây là AI Design Spec cho JD Library: # AI Design Spec …",
            """{"assistantMessage": "Đã tạo.", "aiDesignSpecContent": "# AI Design Spec\n## 1. Project Goal\nbản hỏi lại"}""");

        var spec = await GenerateAsync(llm);

        Assert.Contains("bản hỏi lại", spec);
        Assert.Equal(new[] { "BAAiDesignSpec", "BAAiDesignSpecRetry" }, llm.Purposes);
        Assert.EndsWith(RequirementDocsService.SpecFormatReminder, llm.LastUserMessages[1]);
        // Lượt hỏi lại giữ nguyên system và tiền tố prompt (đọc từ cache).
        Assert.StartsWith(llm.LastUserMessages[0], llm.LastUserMessages[1]);
    }

    [Fact]
    public async Task StillUnreadableAfterRetry_Throws_AndSavesNoSpec()
    {
        var llm = new ScriptedLlm("văn xuôi thuần", "vẫn văn xuôi");

        await Assert.ThrowsAsync<InvalidOperationException>(() => GenerateAsync(llm));

        Assert.Equal(new[] { "BAAiDesignSpec", "BAAiDesignSpecRetry" }, llm.Purposes);
        Assert.Null(await SavedSpecAsync());
    }

    // ===== Sinh theo nhiều lượt khi có bản thiết kế UX: khung + nhóm màn song song, §6b tất định =====

    private static readonly string[] DesignedScreens =
        { "Permit List", "Permit Detail", "New Permit", "Approval Queue", "LOTO Board", "Contractor Registry", "Reports" };

    [Fact]
    public async Task WithBlueprint_WritesSkeleton_ThenScreenBatchesInParallel_AndAssemblesSection6InOrder()
    {
        await SeedDesignAsync(withMatrix: true);
        var llm = new SplitLlm();

        var spec = await GenerateAsync(llm, parallel: true);

        // 7 màn ⇒ 3 nhóm (3, 2, 2), một lượt khung trước, không lượt sửa nào (§6 khớp đúng bản thiết kế).
        Assert.Equal("BAAiDesignSpec", llm.Purposes[0]);
        Assert.Equal(3, llm.Purposes.Count(p => p == "BAAiDesignSpecScreens"));
        Assert.Equal(4, llm.Purposes.Count);
        Assert.True(llm.MaxConcurrentBatches > 1, "các nhóm màn phải chạy song song");
        Assert.EndsWith(RequirementDocsService.SpecSkeletonInstruction, llm.SkeletonPrompt);

        // Mỗi nhóm: cùng tiền tố prompt với lượt khung (cache) + bản khung (có §8) + đúng các màn của nhóm.
        var skeletonPrefix = llm.SkeletonPrompt[..^RequirementDocsService.SpecSkeletonInstruction.Length].TrimEnd();
        Assert.All(llm.BatchPrompts, p =>
        {
            Assert.StartsWith(skeletonPrefix, p);
            Assert.Contains("- BR-1: Permit chuyển Draft → Submitted", p);
        });
        Assert.Contains(llm.BatchPrompts, p => p.Contains("- Permit List\n- Permit Detail\n- New Permit\n"));

        // §6 ghép theo đúng thứ tự + tên bản thiết kế, số do code đánh; dòng giữ chỗ của khung đã bị thay.
        var expected = DesignedScreens.Select((n, i) => $"### 6.{i + 1}. {n}").ToList();
        var headings = spec.Split('\n').Where(l => l.StartsWith("### 6.")).ToList();
        Assert.Equal(expected, headings);
        Assert.Contains("- Route: /loto-board", spec);
        Assert.DoesNotContain("Hệ thống ghép đặc tả từng màn", spec);
        Assert.Contains("- BR-1: Permit chuyển Draft → Submitted", spec);

        // §6b đến từ bảng phân quyền, không từ model; đứng ngay sau §6 và trước §6c.
        Assert.DoesNotContain("PM-99", spec);
        Assert.Contains("- PM-1 (Permit List): Create permit — Bosch PIC (của mình), HSE Officer (tất cả)", spec);
        Assert.True(spec.IndexOf("### 6.7. Reports", StringComparison.Ordinal) < spec.IndexOf("## 6b. Permission Matrix", StringComparison.Ordinal));
        Assert.True(spec.IndexOf("## 6b. Permission Matrix", StringComparison.Ordinal) < spec.IndexOf(UxSpecSections.BlueprintHeading, StringComparison.Ordinal));
        Assert.Equal(1, CountOccurrences(spec, "## 6b."));

        // Spec lưu đúng bản đã ghép.
        Assert.Contains("### 6.7. Reports", await SavedSpecAsync());
    }

    [Fact]
    public async Task WithBlueprint_WithoutScopeFactory_RunsBatchesSequentially()
    {
        await SeedDesignAsync(withMatrix: false);
        var llm = new SplitLlm();

        var spec = await GenerateAsync(llm, parallel: false);

        Assert.Equal(1, llm.MaxConcurrentBatches);
        Assert.Equal(3, llm.Purposes.Count(p => p == "BAAiDesignSpecScreens"));
        // Chưa chốt bảng phân quyền ⇒ §6b là đúng một bullet "- Không có", do code viết.
        Assert.Contains("## 6b. Permission Matrix\n- Không có\n", spec);
        Assert.DoesNotContain("PM-99", spec);
    }

    [Fact]
    public async Task FailedBatch_IsRetriedOnce_OnItsOwn()
    {
        await SeedDesignAsync(withMatrix: true);
        var llm = new SplitLlm { FailuresFor = { ["Approval Queue"] = 1 } };

        var spec = await GenerateAsync(llm, parallel: true);

        Assert.Equal(1, llm.Purposes.Count(p => p == "BAAiDesignSpecScreensRetry"));
        Assert.Equal(3, llm.Purposes.Count(p => p == "BAAiDesignSpecScreens"));
        Assert.Contains("### 6.4. Approval Queue", spec);
    }

    [Fact]
    public async Task BatchStillFailingAfterRetry_FailsTheStep_AndSavesNoSpec()
    {
        await SeedDesignAsync(withMatrix: true);
        var llm = new SplitLlm { FailuresFor = { ["Approval Queue"] = 2 } };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => GenerateAsync(llm, parallel: true));

        Assert.Contains("screen batch", ex.Message);
        Assert.Equal(1, llm.Purposes.Count(p => p == "BAAiDesignSpecScreensRetry"));
        Assert.Null(await SavedSpecAsync());
    }

    [Fact]
    public async Task WithoutBlueprint_KeepsSingleCall_AndStillRendersSection6b()
    {
        var llm = new ScriptedLlm(
            """{"assistantMessage": "Đã tạo.", "aiDesignSpecContent": "# AI Design Spec\n## 6. Screens To Generate\n### 6.1. JD List\n## 6b. Permission Matrix\n- PM-1 (JD List): xem — Ai Đó (tất cả)\n## 7. UI/UX Direction\n- card"}""");

        var spec = await GenerateAsync(llm);

        Assert.Equal(new[] { "BAAiDesignSpec" }, llm.Purposes);
        Assert.DoesNotContain(RequirementDocsService.SpecSkeletonInstruction, llm.LastUserMessages[0]);
        Assert.DoesNotContain("Ai Đó", spec);
        Assert.Contains("## 6b. Permission Matrix\n- Không có\n\n## 7. UI/UX Direction", spec);
    }

    // §8 do lượt khung viết ⇒ đối chiếu quy tắc với Brief và sửa NGAY trên bản khung, trước các lượt nhóm màn: BR
    // vòng sửa thêm vào phải có mặt trong prompt của mọi nhóm (để màn dẫn chiếu được), và prompt vòng sửa không chở §6.
    [Fact]
    public async Task RuleGap_IsFixedOnTheSkeleton_BeforeScreenBatches()
    {
        await SeedDesignAsync(withMatrix: true);
        await SetBriefAsync(Brief + "\n## Business rules\n- Giấy phép hàn phải có người giám sát lửa túc trực");
        var llm = new SplitLlm { ParityFixRule = "- BR-2: Giấy phép hàn phải có người giám sát lửa túc trực" };

        var spec = await GenerateAsync(llm, parallel: true);

        Assert.Equal(new[] { "BAAiDesignSpec", "BAAiDesignSpecParityFix" }, llm.Purposes.Take(2));
        Assert.Equal(3, llm.Purposes.Count(p => p == "BAAiDesignSpecScreens"));
        Assert.Equal(5, llm.Purposes.Count);
        Assert.DoesNotContain("### 6.1.", llm.ParityFixPrompt);
        Assert.All(llm.BatchPrompts, p => Assert.Contains("- BR-2: Giấy phép hàn phải có người giám sát lửa túc trực", p));
        Assert.Equal(1, CountOccurrences(spec, "- BR-2:"));
    }

    // Màn mà nhóm của nó bỏ sót được viết bù bằng một lượt nhóm màn riêng — không đi vòng sửa parity (chở cả spec)
    // và không bị nối cuối §6: thứ tự vẫn là thứ tự bản thiết kế.
    [Fact]
    public async Task MissingScreen_IsRefilledOnItsOwn_AndKeepsDesignOrder()
    {
        await SeedDesignAsync(withMatrix: true);
        var llm = new SplitLlm { Omit = { "Approval Queue" } };

        var spec = await GenerateAsync(llm, parallel: true);

        Assert.Equal(1, llm.Purposes.Count(p => p == RequirementDocsService.ScreensRefillPurpose));
        Assert.DoesNotContain("BAAiDesignSpecParityFix", llm.Purposes);
        var refillPrompt = Assert.Single(llm.RefillPrompts);
        Assert.Contains("1 MÀN sau", refillPrompt);
        Assert.Contains("- Approval Queue\n", refillPrompt);

        var expected = DesignedScreens.Select((n, i) => $"### 6.{i + 1}. {n}").ToList();
        Assert.Equal(expected, spec.Split('\n').Where(l => l.StartsWith("### 6.")).ToList());
    }

    [Fact]
    public async Task RefillThatStillMisses_FailsOpen_WithTheScreensWritten()
    {
        await SeedDesignAsync(withMatrix: true);
        var llm = new SplitLlm { Omit = { "Approval Queue" }, OmitOnRefill = true };

        var spec = await GenerateAsync(llm, parallel: true);

        Assert.Equal(1, llm.Purposes.Count(p => p == RequirementDocsService.ScreensRefillPurpose));
        Assert.DoesNotContain("Approval Queue", spec.Split('\n').Where(l => l.StartsWith("### 6.")));
        Assert.Contains("### 6.4. LOTO Board", spec);
        Assert.NotNull(await SavedSpecAsync());
    }

    // Bản khung viết §10 trước khi có chi tiết màn ⇒ giả định cấp field của các lượt nhóm màn được nối vào §10.
    [Fact]
    public async Task ScreenBatchAssumptions_AreAppendedToSection10()
    {
        await SeedDesignAsync(withMatrix: true);
        var llm = new SplitLlm
        {
            AssumptionsFor =
            {
                ["Permit List"] = new[] { "Ngày bắt đầu là bắt buộc khi tạo giấy phép" },
                ["LOTO Board"] = new[] { "Ngày bắt đầu là bắt buộc khi tạo giấy phép.", "Khoá LOTO chọn từ danh sách khoá đã đăng ký" }
            }
        };

        var spec = await GenerateAsync(llm, parallel: true);

        var section10 = spec[spec.IndexOf("## 10. Assumptions", StringComparison.Ordinal)..];
        Assert.DoesNotContain("- Không có", section10);
        Assert.Equal(1, CountOccurrences(section10, "Ngày bắt đầu là bắt buộc"));
        Assert.Contains("- Khoá LOTO chọn từ danh sách khoá đã đăng ký", section10);
    }

    private async Task SetBriefAsync(string content)
    {
        await using var db = NewDb();
        var doc = await db.ProjectDocuments.FirstAsync(x => x.ProjectId == _projectId && x.FileName == _catalog.ProductBrief.FileName);
        doc.Content = content;
        await db.SaveChangesAsync();
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        for (var i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + value.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    private async Task SeedDesignAsync(bool withMatrix)
    {
        var bp = new UxBlueprint
        {
            Version = 2,
            Tasks = { new UxTask { Id = "T-01", Name = "Create permit", Actors = { "Bosch PIC" } } },
            Screens = DesignedScreens.Select((name, i) => new UxScreen
            {
                Id = $"S-{i + 1:00}",
                Name = name,
                Pattern = UxPattern.List,
                Audience = { "Bosch PIC" },
                Actions = i == 0 ? new List<UxAction> { new() { Task = "T-01", Label = "New Permit", Placement = UxPlacement.Toolbar } } : new List<UxAction>()
            }).ToList()
        };

        await using var db = NewDb();
        var project = await db.Projects.FirstAsync(p => p.Id == _projectId);
        project.UxBlueprint = UxBlueprintBuilder.Serialize(bp);
        if (withMatrix)
        {
            project.PermissionMatrix = System.Text.Json.JsonSerializer.Serialize(new List<PermissionMatrixRow>
            {
                new()
                {
                    TaskId = "T-01", Screen = "Permit List", Function = "Create permit",
                    Grants =
                    {
                        new PermissionGrant { Role = "Bosch PIC", Scope = PermissionScope.Own },
                        new PermissionGrant { Role = "HSE Officer", Scope = PermissionScope.All },
                        new PermissionGrant { Role = "Contractor", Scope = PermissionScope.None }
                    }
                }
            });
        }
        await db.SaveChangesAsync();
    }

    private async Task<string> GenerateAsync(ILlmClient llm, bool parallel = false)
    {
        await using var db = NewDb();
        IServiceScopeFactory? scopes = parallel
            ? new ServiceCollection().AddSingleton(llm).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>()
            : null;
        return await NewSut(db, llm, scopes).GenerateAiDesignSpecAsync(_projectId, Version);
    }

    private async Task<string?> SavedSpecAsync()
    {
        await using var db = NewDb();
        return await db.ProjectDocuments
            .Where(x => x.ProjectId == _projectId && x.FileName == _catalog.AiDesignSpec.FileName)
            .Select(x => x.Content)
            .FirstOrDefaultAsync();
    }

    private RequirementDocsService NewSut(AppDbContext db, ILlmClient llm, IServiceScopeFactory? scopes = null)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["AgentWorkspace:RootPath"] = _workspaceRoot })
            .Build();
        var prompts = new StubPrompts();
        var templates = new RequirementTemplateService(new FakeWebHostEnvironment());

        return new RequirementDocsService(
            db,
            llm,
            templates,
            new RequirementPromptBuilder(),
            new RequirementResponseParser(),
            new RequirementDocumentGenerator(
                db,
                templates,
                new DocxTemplateWriter(),
                _catalog,
                new LocalArtifactStorage(new WorkspacePathResolver(config), NullLogger<LocalArtifactStorage>.Instance)),
            prompts,
            _catalog,
            new OrganizationContextService(db, prompts,
                new OrgChartProvider(db, new MemoryCache(new MemoryCacheOptions())),
                new MemoryCache(new MemoryCacheOptions()), NullLogger<OrganizationContextService>.Instance),
            new BAAgentResolver(db),
            scopes);
    }

    private AppDbContext NewDb() => new(_options, new PassthroughApiKeyProtector());

    public void Dispose()
    {
        _connection.Dispose();
        try { Directory.Delete(_workspaceRoot, true); } catch { /* dọn tạm, lỗi bỏ qua */ }
    }

    // Trả lần lượt các phản hồi đã soạn cho lời gọi spec/hỏi lại; vòng sửa parity (nếu đối chiếu kêu lệch)
    // thất bại để giữ bản vòng đầu — test không phụ thuộc vào bộ đối chiếu.
    private sealed class ScriptedLlm : ILlmClient
    {
        private readonly Queue<string> _responses;
        public readonly List<string> Purposes = new();
        public readonly List<string> LastUserMessages = new();
        public BAAiDesignSpecResult? StructuredValue;

        public ScriptedLlm(params string[] responses) => _responses = new Queue<string>(responses);

        public Task<LlmCallResult> ChatWithLogAsync(AiModel model, List<ChatMessage> messages, ModelCallLogContext logContext, Action<string>? onToken = null, CancellationToken cancellationToken = default)
            => Task.FromResult(new LlmCallResult { IsSuccess = false, ErrorMessage = "not used in this test" });

        public Task<(LlmCallResult Result, T? Value)> ChatStructuredAsync<T>(AiModel model, List<ChatMessage> messages, ModelCallLogContext logContext, Action<string>? onToken = null, CancellationToken cancellationToken = default) where T : class
        {
            if (logContext.Purpose == "BAAiDesignSpecParityFix")
                return Task.FromResult((new LlmCallResult { IsSuccess = false, ErrorMessage = "parity fix not scripted" }, (T?)null));

            Purposes.Add(logContext.Purpose);
            LastUserMessages.Add(messages.Last(m => m.Role == ChatRole.User).Text);
            var content = _responses.Dequeue();
            // Như LlmClient thật: structured value là bản deserialize thẳng từ text (null nếu không khớp T).
            var value = Purposes.Count == 1 && StructuredValue != null
                ? (T?)(object)StructuredValue
                : LlmJson.TryDeserialize<T>(content, requireKnownProperty: true);
            return Task.FromResult((new LlmCallResult { IsSuccess = true, Content = content }, value));
        }
    }

    // Model giả cho đường nhiều lượt: lượt khung trả bản khung (kèm một §6b tự viết để chứng minh nó bị thay),
    // lượt nhóm màn đọc danh sách màn trong lời dặn cuối prompt và trả một khối `### <tên>` cho mỗi màn. Đếm số
    // lượt nhóm chạy đồng thời. FailuresFor[màn] = số lần nhóm chứa màn đó thất bại trước khi thành công.
    private sealed class SplitLlm : ILlmClient
    {
        private readonly object _gate = new();
        private int _running;
        public readonly List<string> Purposes = new();
        public readonly List<string> BatchPrompts = new();
        public readonly Dictionary<string, int> FailuresFor = new();
        // Màn mà lượt nhóm màn "quên" viết; OmitOnRefill ⇒ lượt viết bù cũng quên.
        public readonly HashSet<string> Omit = new();
        public bool OmitOnRefill;
        public readonly Dictionary<string, string[]> AssumptionsFor = new();
        // Vòng sửa parity: null ⇒ lời gọi thất bại; có giá trị ⇒ trả đúng một phần thêm vào §8.
        public string? ParityFixRule;
        public string ParityFixPrompt = "";
        public readonly List<string> RefillPrompts = new();
        public string SkeletonPrompt = "";
        public int MaxConcurrentBatches;

        private const string Skeleton =
            "# AI Design Spec\n## 1. Project Goal\nPTW\n## 2. Target Users / Actors\n- Bosch PIC: người xin giấy phép\n"
            + "## 6. Screens To Generate\n(Hệ thống ghép đặc tả từng màn ở các lượt sau)\n"
            + "## 6b. Permission Matrix\n- PM-99 (Permit List): bịa — Ai Đó (tất cả)\n"
            + "## 7. UI/UX Direction\n- enterprise dashboard\n"
            + "## 8. Business Rules\n- BR-1: Permit chuyển Draft → Submitted khi Bosch PIC bấm «Submit»\n"
            + "## 9. Developer Instructions\n- POC một file\n## 10. Assumptions\n- Không có";

        public Task<LlmCallResult> ChatWithLogAsync(AiModel model, List<ChatMessage> messages, ModelCallLogContext logContext, Action<string>? onToken = null, CancellationToken cancellationToken = default)
            => Task.FromResult(new LlmCallResult { IsSuccess = false, ErrorMessage = "not used in this test" });

        public async Task<(LlmCallResult Result, T? Value)> ChatStructuredAsync<T>(AiModel model, List<ChatMessage> messages, ModelCallLogContext logContext, Action<string>? onToken = null, CancellationToken cancellationToken = default) where T : class
        {
            var user = messages.Last(m => m.Role == ChatRole.User).Text;
            lock (_gate) Purposes.Add(logContext.Purpose);

            if (logContext.Purpose == "BAAiDesignSpec")
            {
                SkeletonPrompt = user;
                var content = System.Text.Json.JsonSerializer.Serialize(new { assistantMessage = "Đã tạo khung.", aiDesignSpecContent = Skeleton });
                return (new LlmCallResult { IsSuccess = true, Content = content }, LlmJson.TryDeserialize<T>(content, requireKnownProperty: true));
            }

            if (logContext.Purpose == "BAAiDesignSpecParityFix")
            {
                ParityFixPrompt = user;
                if (ParityFixRule == null)
                    return (new LlmCallResult { IsSuccess = false, ErrorMessage = "parity fix not scripted" }, null);
                var patch = System.Text.Json.JsonSerializer.Serialize(new
                {
                    assistantMessage = "Đã bổ sung.",
                    additions = new[] { new { section = "## 8. Business Rules", markdown = ParityFixRule } }
                });
                return (new LlmCallResult { IsSuccess = true, Content = patch }, LlmJson.TryDeserialize<T>(patch, requireKnownProperty: true));
            }

            if (!logContext.Purpose.StartsWith("BAAiDesignSpecScreens", StringComparison.Ordinal))
                return (new LlmCallResult { IsSuccess = false, ErrorMessage = "not scripted" }, null);

            var refill = logContext.Purpose.StartsWith(RequirementDocsService.ScreensRefillPurpose, StringComparison.Ordinal);
            var marker = user.IndexOf("LƯỢT NÀY CHỈ VIẾT ĐẶC TẢ", StringComparison.Ordinal);
            var names = user[marker..].Split('\n').Skip(1).TakeWhile(l => l.StartsWith("- ")).Select(l => l[2..]).ToList();

            lock (_gate)
            {
                if (refill)
                    RefillPrompts.Add(user);
                else
                    BatchPrompts.Add(user);
                _running++;
                MaxConcurrentBatches = Math.Max(MaxConcurrentBatches, _running);
            }
            try
            {
                await Task.Delay(100, cancellationToken);
            }
            finally
            {
                lock (_gate) _running--;
            }

            lock (_gate)
            {
                var failing = names.FirstOrDefault(n => FailuresFor.TryGetValue(n, out var left) && left > 0);
                if (failing != null)
                {
                    FailuresFor[failing]--;
                    return (new LlmCallResult { IsSuccess = false, ErrorMessage = "gateway closed the connection" }, null);
                }
            }

            var written = names.Where(n => !Omit.Contains(n) || (refill && !OmitOnRefill)).ToList();
            var markdown = string.Join("\n", written.Select(n => $"### {n}\n- Route: /{n.ToLowerInvariant().Replace(' ', '-')}\n- Dẫn chiếu BR-1"));
            var assumptions = written.SelectMany(n => AssumptionsFor.TryGetValue(n, out var a) ? a : Array.Empty<string>()).ToArray();
            var json = System.Text.Json.JsonSerializer.Serialize(new { assistantMessage = "Đã viết.", screensMarkdown = markdown, assumptions });
            return (new LlmCallResult { IsSuccess = true, Content = json }, LlmJson.TryDeserialize<T>(json, requireKnownProperty: true));
        }
    }

    private sealed class StubPrompts : PromptTemplateService
    {
        public StubPrompts() : base(null!) { }
        public override string Get(string relativePath) => "## prompt stub — trả JSON";
    }

    private sealed class FakeWebHostEnvironment : IWebHostEnvironment
    {
        public string WebRootPath { get; set; } = Path.GetTempPath();
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ApplicationName { get; set; } = "tests";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public string EnvironmentName { get; set; } = "Test";
    }
}
