using ICOGenerator.Application.Requirements;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Workflows;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using ICOGenerator.Services.Requirements.Chat;
using ICOGenerator.Services.Requirements.Ux;

namespace ICOGenerator.Tests.Requirements;

// Ghi chú trên Product Brief → gom thành MỘT lượt user trong hội thoại + chạy lại workflow soạn draft,
// và LƯU thành dòng lịch sử (PocComment, Target=Brief). Đi qua transcript (không sửa thẳng file) để Brief
// luôn sinh từ nguồn sự thật là hội thoại; lưu dòng riêng vì transcript không phân biệt được lượt nào là
// ghi chú review, và sau khi Brief lên version mới thì không còn cách nào truy lại bản cũ bị chê gì.
public class ReviseBriefFromNotesUseCaseTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly Guid _projectId = Guid.NewGuid();

    public ReviseBriefFromNotesUseCaseTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;

        using var db = NewDb();
        db.Database.EnsureCreated();
        var model = new AiModel { Id = Guid.NewGuid(), ModelId = "m" };
        db.AiModels.Add(model);
        db.Agents.Add(new Agent { Id = Guid.NewGuid(), RoleKey = AgentRoleKey.BusinessAnalyst, AiModelId = model.Id });
        db.Projects.Add(new Project { Id = _projectId, Name = "P" });
        db.SaveChanges();
    }

    [Fact]
    public async Task ExecuteAsync_AppendsUserTurn_AndTriggersDraft()
    {
        var orchestrator = new FakeOrchestrator();
        await using var db = NewDb();
        var sut = NewSut(db, orchestrator);

        var result = await sut.ExecuteAsync(_projectId, new List<BriefNote>
        {
            new() { Quote = "đơn nghỉ phép", Note = "đổi thành đơn xin nghỉ" },
            new() { Quote = "", Note = "thêm mục báo cáo" }
        });

        Assert.Equal(ReviseBriefResult.Ok, result);
        Assert.Equal(_projectId, orchestrator.StartedProjectId);
        // KHÔNG gộp vào run đang bay: lượt này vừa ghi thêm một lượt user (các ghi chú), mà run đang chạy
        // đã đọc transcript từ trước — gộp là nuốt mất đúng phản hồi người dùng vừa gửi.
        Assert.False(orchestrator.StartedWithCoalesce);

        await using var verify = NewDb();
        var turn = await verify.AgentConversations.SingleAsync(c => c.ProjectId == _projectId);
        Assert.Equal("user", turn.Role);
        Assert.Contains("đổi thành đơn xin nghỉ", turn.Message);
        Assert.Contains("thêm mục báo cáo", turn.Message);
        Assert.Contains("đơn nghỉ phép", turn.Message);
    }

    [Fact]
    public async Task ExecuteAsync_SavesEachNote_AsDraftStampedHistoryRow()
    {
        await using var db = NewDb();

        await NewSut(db, new FakeOrchestrator()).ExecuteAsync(_projectId, new List<BriefNote>
        {
            new() { Quote = "đơn nghỉ phép", Note = "đổi thành đơn xin nghỉ" },
            new() { Quote = "", Note = "thêm mục báo cáo" }
        }, createdByUsername: "user");

        await using var verify = NewDb();
        var notes = await verify.PocComments.OrderBy(c => c.Comment).ToListAsync();
        Assert.Equal(2, notes.Count);
        Assert.All(notes, n =>
        {
            Assert.Equal(PocCommentTarget.Brief, n.Target);
            // "draft" chứ không phải V{n}: bản đang xem chưa được duyệt. ApproveRequirementUseCase nâng
            // dấu này lên V{n} cùng lúc với file draft.
            Assert.Equal("draft", n.BriefVersion);
            Assert.Equal(PocCommentRoute.Requirement, n.Route);
            Assert.Equal("user", n.CreatedByUsername);
        });
        // Ghi chú chung (không bôi đen đoạn nào) vẫn là một dòng — Quote rỗng, không mất.
        Assert.Equal("", notes.Single(n => n.Comment == "thêm mục báo cáo").Quote);
        Assert.Equal("đơn nghỉ phép", notes.Single(n => n.Comment == "đổi thành đơn xin nghỉ").Quote);
    }

    [Fact]
    public async Task ExecuteAsync_NoNotes_ReturnsNoNotes_AndDoesNotTrigger()
    {
        var orchestrator = new FakeOrchestrator();
        await using var db = NewDb();

        var result = await NewSut(db, orchestrator).ExecuteAsync(_projectId, new List<BriefNote>
        {
            new() { Quote = "x", Note = "   " } // ghi chú rỗng bị loại
        });

        Assert.Equal(ReviseBriefResult.NoNotes, result);
        Assert.Null(orchestrator.StartedProjectId);
        Assert.Equal(0, await NewDb().AgentConversations.CountAsync());
    }

    // Ghi chú về TỔ CHỨC MÀN HÌNH phải tới được agent UI/UX — nó tổ chức màn từ khối JSON, không đọc hội
    // thoại. Ca thật: "Lab cần màn riêng" chỉ nằm trong transcript và bị gom thành tab của Claim List.
    [Fact]
    public async Task ExecuteAsync_ScreenNotes_AreKeptAsDesignNotes_ContentNotesAreNot()
    {
        await using (var seed = NewDb())
        {
            var project = await seed.Projects.SingleAsync(p => p.Id == _projectId);
            project.UxBlueprint = UxBlueprintBuilder.Serialize(new UxBlueprint
            {
                Screens = { new UxScreen { Id = "S-01", Name = "Claim List" } }
            });
            await seed.SaveChangesAsync();
        }

        await using var db = NewDb();
        await NewSut(db, new FakeOrchestrator()).ExecuteAsync(_projectId, new List<BriefNote>
        {
            new() { Quote = "", Note = "Lab cần một màn hình riêng xếp hàng mẫu theo độ gấp" },
            new() { Quote = "", Note = "Thiếu mốc hạn nguyên nhân gốc 10 ngày" }
        });

        await using var verify = NewDb();
        var saved = UxBlueprintBuilder.Parse((await verify.Projects.SingleAsync(p => p.Id == _projectId)).UxBlueprint);
        var note = Assert.Single(saved.DesignNotes);
        Assert.Equal("Lab cần một màn hình riêng xếp hàng mẫu theo độ gấp", note.Text);
    }

    // Ghi chú bấm từ THẺ MÀN HÌNH ở tab "Trực quan" là góp ý về đúng màn đó dù lời ghi chú không nhắc chữ
    // "màn"/"nút" — vẫn vào DesignNotes, kèm tên màn để agent UI/UX biết nó nói về màn nào.
    [Fact]
    public async Task ExecuteAsync_ScreenCardNote_IsKeptAsDesignNote_WithTheScreenName()
    {
        await using (var seed = NewDb())
        {
            var project = await seed.Projects.SingleAsync(p => p.Id == _projectId);
            project.UxBlueprint = UxBlueprintBuilder.Serialize(new UxBlueprint
            {
                Screens = { new UxScreen { Id = "S-01", Name = "Claim List" } }
            });
            await seed.SaveChangesAsync();
        }

        await using var db = NewDb();
        await NewSut(db, new FakeOrchestrator()).ExecuteAsync(_projectId, new List<BriefNote>
        {
            new() { Quote = BriefNote.ScreenCardQuote("Claim List"), Note = "Thiếu cột phòng ban" },
            new() { Quote = BriefNote.FlowStepQuote("Gửi claim", 2, "Lab", "Xếp mẫu"), Note = "Thiếu mốc 10 ngày" }
        });

        await using var verify = NewDb();
        var saved = UxBlueprintBuilder.Parse((await verify.Projects.SingleAsync(p => p.Id == _projectId)).UxBlueprint);
        var note = Assert.Single(saved.DesignNotes);
        Assert.Equal("Màn hình «Claim List»: Thiếu cột phòng ban", note.Text);
    }

    [Theory]
    [InlineData("Màn hình «Claim List»", true, "Claim List")]
    [InlineData("Màn hình chính của ứng dụng", false, "")]
    [InlineData("", false, "")]
    public void ScreenCardQuote_RoundTrips(string quote, bool expected, string screen)
    {
        Assert.Equal(expected, BriefNote.TryParseScreenCard(quote, out var name));
        Assert.Equal(screen, name);
        Assert.True(BriefNote.TryParseScreenCard(BriefNote.ScreenCardQuote(" Approval Queue "), out var parsed));
        Assert.Equal("Approval Queue", parsed);
    }

    // Chưa có bản thiết kế ⇒ không dựng một bản rỗng chỉ để chở ghi chú: lần thiết kế đầu đọc cả hội thoại.
    [Fact]
    public async Task ExecuteAsync_ScreenNotes_WithoutBlueprint_LeaveItUntouched()
    {
        await using var db = NewDb();
        await NewSut(db, new FakeOrchestrator()).ExecuteAsync(_projectId, new List<BriefNote>
        {
            new() { Quote = "", Note = "cần trang riêng cho việc của tôi" }
        });

        await using var verify = NewDb();
        Assert.False(UxBlueprintBuilder.IsDesigned((await verify.Projects.SingleAsync(p => p.Id == _projectId)).UxBlueprint));
    }

    [Theory]
    [InlineData("mỗi người cần một trang 'việc của tôi hôm nay'", true)]
    [InlineData("đưa nút Duyệt lên đầu trang chi tiết", true)]
    [InlineData("gộp hai tab này lại", true)]
    [InlineData("trạng thái Chờ Lab đặt sai thứ tự", false)]
    [InlineData("nhà máy ở Hồ Chí Minh, không phải Đồng Nai", false)]
    public void IsAboutScreens_RecognisesScreenVocabularyOnly(string note, bool expected) =>
        Assert.Equal(expected, ReviseBriefFromNotesUseCase.IsAboutScreens(note));

    private static ReviseBriefFromNotesUseCase NewSut(AppDbContext db, IWorkflowOrchestrator orchestrator) =>
        new(db, new BAConversationLog(db), new BAAgentResolver(db), new GenerateRequirementDraftUseCase(orchestrator));

    private AppDbContext NewDb() => new(_options, new PassthroughApiKeyProtector());

    public void Dispose() => _connection.Dispose();

    private sealed class FakeOrchestrator : IWorkflowOrchestrator
    {
        public Guid? StartedProjectId;
        public bool StartedWithCoalesce;
        public Task<Guid> StartRequirementDraftWorkflowAsync(Guid projectId, bool coalesceWithActiveRun = false)
        {
            StartedProjectId = projectId;
            StartedWithCoalesce = coalesceWithActiveRun;
            return Task.FromResult(Guid.NewGuid());
        }
        public Task<Guid> StartDeliveryWorkflowAsync(Guid projectId, string v, string s) => Task.FromResult(Guid.NewGuid());
        public Task<Guid> StartAiDesignSpecWorkflowAsync(Guid projectId, string v) => Task.FromResult(Guid.NewGuid());
    }
}
