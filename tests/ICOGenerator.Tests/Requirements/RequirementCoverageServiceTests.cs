using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Services.Llm;
using ICOGenerator.Services.Prompts;
using ICOGenerator.Services.Requirements;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Xunit;
using ICOGenerator.Services.Requirements.Chat;
using ICOGenerator.Services.Requirements.Coverage;
using ICOGenerator.Services.Requirements.Interview;
using ICOGenerator.Services.Llm.CallLogs;

namespace ICOGenerator.Tests.Requirements;

// "Bản đồ bao phủ yêu cầu" + "danh sách câu hỏi" per project: gộp các lượt chat MỚI (kể từ con trỏ) vào
// bảng trạng thái 11 nhóm và danh sách câu hỏi, trong MỘT lời gọi, lưu trên Project.RequirementCoverageMap
// và Project.OpenQuestions. Các test chốt: (1) không có lượt mới thì không gọi LLM, trả bản hiện hành;
// (2) có lượt mới thì gọi LLM một lần, ghi HAI cột + dời con trỏ (bền trong DB); (3) lời gọi lỗi thì THỬ
// LẠI một lần rồi fail-open — giữ bản cũ, KHÔNG dời con trỏ để lượt sau gộp bù, và báo cờ DistillFailed để
// người dùng thấy tiến độ đang cũ; (4) lần gọi sau chỉ gộp phần delta; (5) nhãn nhóm của câu hỏi được chốt
// về đúng một trong 11 nhãn checklist ngay ở đường ghi.
public class RequirementCoverageServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly AiModel _model = new() { Id = Guid.NewGuid(), ModelId = "test" };

    public RequirementCoverageServiceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;

        using var db = NewDb();
        db.Database.EnsureCreated();
        db.AiModels.Add(_model);
        db.SaveChanges();
    }

    [Fact]
    public async Task UpdateAndLoadAsync_NoNewTurns_DoesNotCallLlm_ReturnsCurrentMap()
    {
        var (project, ba) = await SeedAsync(turns: 0, existingMap: CoverageMapFixture.Map("- ★ Mục tiêu / bài toán: [RÕ] app kho"));
        var llm = new FakeLlm();

        await using var db = NewDb();
        var trackedProject = await db.Projects.FirstAsync(p => p.Id == project.Id);
        var trackedBa = await db.Agents.FirstAsync(a => a.Id == ba.Id);

        var coverage = await NewSut(db, llm).UpdateAndLoadAsync(trackedProject, trackedBa, _model);

        Assert.Equal(0, llm.Calls);
        Assert.Equal(new[] { "app kho" }, Assert.Single(CoverageMapParser.Parse(coverage.Map)).Known);
        Assert.False(coverage.DistillFailed);
    }

    [Fact]
    public async Task UpdateAndLoadAsync_NewTurns_CallsLlmOnce_SavesMap_AndAdvancesPointer()
    {
        var (project, ba) = await SeedAsync(turns: 4);
        var llm = new FakeLlm { Reply = CoverageMapFixture.DistillReply("- ★ Mục tiêu / bài toán: [MỘT PHẦN] còn thiếu: luồng chính") };

        await using var db = NewDb();
        var trackedProject = await db.Projects.FirstAsync(p => p.Id == project.Id);
        var trackedBa = await db.Agents.FirstAsync(a => a.Id == ba.Id);

        var coverage = await NewSut(db, llm).UpdateAndLoadAsync(trackedProject, trackedBa, _model);

        Assert.Equal(1, llm.Calls);
        Assert.False(coverage.DistillFailed);
        Assert.Equal(4, trackedProject.CoverageHarvestedTurnCount);

        // Bản đồ được LƯU dạng JSON — model trả về text của format cũ vẫn được đọc và chuẩn hoá sang JSON,
        // đó là đường nâng cấp cho cả model không nhận response_format lẫn dự án có bản đồ cũ trong DB.
        var row = Assert.Single(CoverageMapParser.Parse(coverage.Map));
        Assert.Equal("MỘT PHẦN", row.Status);
        Assert.True(row.IsCore);

        // Câu hỏi đi ra ở CỘT KHÁC, không nằm trong bản đồ — và đi kèm luôn trong kết quả trả về, vì lượt
        // gộp có thể chạy ở một DI scope riêng nên caller không đọc lại entity được.
        Assert.Equal("luồng chính", Assert.Single(coverage.Questions).Text);
        Assert.Equal("Mục tiêu / bài toán", coverage.Questions.Single().Group);
        Assert.DoesNotContain("luồng chính", coverage.Map, StringComparison.Ordinal);

        // Bền trong DB, không chỉ trên entity đang track.
        var reloaded = await NewDb().Projects.FirstAsync(p => p.Id == project.Id);
        Assert.Equal(coverage.Map, reloaded.RequirementCoverageMap);
        Assert.Equal("luồng chính", InterviewOutlookParser.ParseOpenQuestions(reloaded.OpenQuestions).Single().Text);
        Assert.Equal(4, reloaded.CoverageHarvestedTurnCount);
    }

    [Fact]
    public async Task UpdateAndLoadAsync_WhenLlmFails_FailsOpen_KeepsMapAndPointer()
    {
        var (project, ba) = await SeedAsync(turns: 4, existingMap: "bản đồ cũ", harvestedTurnCount: 2);
        var llm = new FakeLlm { Fail = true };

        await using var db = NewDb();
        var trackedProject = await db.Projects.FirstAsync(p => p.Id == project.Id);
        var trackedBa = await db.Agents.FirstAsync(a => a.Id == ba.Id);

        var coverage = await NewSut(db, llm).UpdateAndLoadAsync(trackedProject, trackedBa, _model);

        // Lỗi ⇒ THỬ LẠI đúng một lần trước khi chịu thua: bản đồ đứng im không chỉ làm trễ panel, nó khiến
        // BA dẫn lượt sau bằng bản đồ chưa có câu trả lời vừa rồi và hỏi lại đúng nhóm đó.
        Assert.Equal(2, llm.Calls);
        Assert.Equal("bản đồ cũ", coverage.Map);
        Assert.Equal(2, trackedProject.CoverageHarvestedTurnCount);
        // …và người dùng phải BIẾT bản đồ đang cũ, thay vì tự hỏi vì sao tiến độ không nhích.
        Assert.True(coverage.DistillFailed);
    }

    [Fact]
    public async Task UpdateAndLoadAsync_SecondCallWithoutNewTurns_DoesNotCallLlmAgain()
    {
        var (project, ba) = await SeedAsync(turns: 3);
        var llm = new FakeLlm { Reply = CoverageMapFixture.Map("- ★ Mục tiêu / bài toán: [RÕ] App quản lý kho.") };

        await using var db = NewDb();
        var trackedProject = await db.Projects.FirstAsync(p => p.Id == project.Id);
        var trackedBa = await db.Agents.FirstAsync(a => a.Id == ba.Id);
        var sut = NewSut(db, llm);

        await sut.UpdateAndLoadAsync(trackedProject, trackedBa, _model);
        var coverage = await sut.UpdateAndLoadAsync(trackedProject, trackedBa, _model);

        Assert.Equal(1, llm.Calls);
        Assert.Equal(new[] { "App quản lý kho." }, Assert.Single(CoverageMapParser.Parse(coverage.Map)).Known);
    }

    [Fact]
    public async Task UpdateAndLoadAsync_IncludesBaSuggestions_SoReferentialAnswerKeepsContext()
    {
        // Kịch bản bug gốc: BA hỏi kèm 3 gợi ý, user chọn option tham chiếu "Cả hai mục tiêu trên".
        // Khối hội thoại gộp phải chứa các option đã đưa ra, nếu không distill mất context.
        var ba = new Agent { Id = Guid.NewGuid(), AiModelId = _model.Id };
        var project = new Project { Id = Guid.NewGuid(), Name = "P" };
        var baseTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        await using (var seed = NewDb())
        {
            seed.Agents.Add(ba);
            seed.Projects.Add(project);
            seed.AgentConversations.Add(new AgentConversation
            {
                ProjectId = project.Id,
                AgentId = ba.Id,
                Role = "assistant",
                Message = "Mục tiêu cụ thể của ứng dụng này là gì?",
                Suggestions = "[\"Số hóa quy trình thủ công trên Excel\",\"Chuẩn hóa mẫu JD và quản lý phiên bản\",\"Cả hai mục tiêu trên\"]",
                CreatedAt = baseTime
            });
            seed.AgentConversations.Add(new AgentConversation
            {
                ProjectId = project.Id,
                AgentId = ba.Id,
                Role = "user",
                Message = "Cả hai mục tiêu trên",
                CreatedAt = baseTime.AddSeconds(1)
            });
            await seed.SaveChangesAsync();
        }

        var llm = new FakeLlm { Reply = CoverageMapFixture.Map("- ★ Mục tiêu / bài toán: [RÕ] App quản lý kho.") };
        await using var db = NewDb();
        var trackedProject = await db.Projects.FirstAsync(p => p.Id == project.Id);
        var trackedBa = await db.Agents.FirstAsync(a => a.Id == ba.Id);

        await NewSut(db, llm).UpdateAndLoadAsync(trackedProject, trackedBa, _model);

        Assert.Equal(1, llm.Calls);
        Assert.NotNull(llm.LastUserMessage);
        // Cả hai option "thực" phải xuất hiện để "Cả hai mục tiêu trên" nối được về đúng nội dung.
        Assert.Contains("Số hóa quy trình thủ công trên Excel", llm.LastUserMessage);
        Assert.Contains("Chuẩn hóa mẫu JD và quản lý phiên bản", llm.LastUserMessage);
        Assert.Contains("Cả hai mục tiêu trên", llm.LastUserMessage);
    }

    [Fact]
    public async Task UpdateAndLoadAsync_IncludesSourceFileText_SoMapCreditsAttachedDocs()
    {
        // Bản đồ là nguồn chân lý của cổng "Write Requirement" ⇒ distill phải thấy text tài liệu nguồn,
        // nếu không bản đồ treo [CHƯA HỎI] những thứ tài liệu đính kèm đã trả lời và cổng chặn oan.
        var (project, ba) = await SeedAsync(turns: 2);
        await using (var seed = NewDb())
        {
            seed.ProjectSourceFiles.Add(new ProjectSourceFile
            {
                ProjectId = project.Id,
                FileName = "quy-trinh-duyet.pdf",
                ContentType = "application/pdf",
                ExtractedText = "Quy trình duyệt: nhân viên gửi đơn, trưởng phòng duyệt trong 2 ngày."
            });
            await seed.SaveChangesAsync();
        }

        var llm = new FakeLlm { Reply = CoverageMapFixture.Map("- ★ Mục tiêu / bài toán: [RÕ] App quản lý kho.") };
        await using var db = NewDb();
        var trackedProject = await db.Projects.FirstAsync(p => p.Id == project.Id);
        var trackedBa = await db.Agents.FirstAsync(a => a.Id == ba.Id);

        await NewSut(db, llm).UpdateAndLoadAsync(trackedProject, trackedBa, _model);

        Assert.Equal(1, llm.Calls);
        Assert.NotNull(llm.LastUserMessage);
        Assert.Contains("quy-trinh-duyet.pdf", llm.LastUserMessage);
        Assert.Contains("trưởng phòng duyệt trong 2 ngày", llm.LastUserMessage);
    }

    // Dòng «Thông báo / nhắc nhở» kẹt [MỘT PHẦN] với một mẩu "còn thiếu" — ca thật ở dự án "JD Libary 7".
    // Nhóm này không chốt ở buổi phỏng vấn, nên đường ghi phải tự đặt dòng về trạng thái không chặn (xem
    // CoverageUnaskedGroupGuard) thay vì trông chờ distiller bỏ câu hỏi cũ.
    [Fact]
    public async Task UpdateAndLoadAsync_SettlesTheNotificationRow_AndDropsItsDeadQuestion()
    {
        var (project, ba) = await SeedAsync(turns: 2);

        // Lượt distill trả về đúng dòng tự mâu thuẫn của ca thật: vừa nói đã chốt vừa nói chưa rõ.
        var llm = new FakeLlm
        {
            Reply = CoverageMapFixture.DistillReply("- Thông báo / nhắc nhở: [MỘT PHẦN] Đã chốt To/CC riêng từng sự kiện. "
                + "còn thiếu: Chưa rõ người nhận cho từng sự kiện thông báo")
        };

        await using var db = NewDb();
        var trackedProject = await db.Projects.FirstAsync(p => p.Id == project.Id);
        var trackedBa = await db.Agents.FirstAsync(a => a.Id == ba.Id);

        var coverage = await NewSut(db, llm).UpdateAndLoadAsync(trackedProject, trackedBa, _model);

        Assert.NotNull(coverage.Map);
        var row = Row(coverage.Map, "Thông báo");
        Assert.Equal("RÕ", row.Status);
        // …và câu hỏi chết của nhóm ấy bị dọn: BA bị cấm hỏi lẻ nó, nên để lại là để một câu không ai đóng
        // được, và CoveragePendingGuard sẽ hạ ngay dòng vừa nâng.
        Assert.DoesNotContain(coverage.Questions, q => q.IsOpen);

        // Bản đã sửa là bản được LƯU: cổng readiness, panel tiến độ và các cổng bảng đọc cùng một sự thật.
        var reloaded = await NewDb().Projects.FirstAsync(p => p.Id == project.Id);
        Assert.Equal("RÕ", Row(reloaded.RequirementCoverageMap, "Thông báo").Status);
    }

    // Người dùng bị kẹt thì không gõ thêm gì cả — họ bấm gửi lại, hoặc tải lại trang. Lượt không có gì mới
    // vẫn phải gỡ được bản đồ kẹt, nếu không lối thoát duy nhất lại chính là lượt chat đang bị chặn.
    [Fact]
    public async Task UpdateAndLoadAsync_RepairsAStuckMap_EvenWithNoNewTurns_WithoutCallingLlm()
    {
        var (project, ba) = await SeedAsync(
            turns: 0,
            existingMap: CoverageMapFixture.Map("- Thông báo / nhắc nhở: [MỘT PHẦN] Email theo sự kiện."),
            existingQuestions: CoverageMapFixture.StoredQuestions(
                "- Thông báo / nhắc nhở: [MỘT PHẦN] còn thiếu: Chưa rõ người nhận cho từng sự kiện thông báo"));

        var llm = new FakeLlm();
        await using var db = NewDb();
        var trackedProject = await db.Projects.FirstAsync(p => p.Id == project.Id);
        var trackedBa = await db.Agents.FirstAsync(a => a.Id == ba.Id);

        var coverage = await NewSut(db, llm).UpdateAndLoadAsync(trackedProject, trackedBa, _model);

        Assert.Equal(0, llm.Calls);
        Assert.Equal("RÕ", Row(coverage.Map, "Thông báo").Status);
    }

    // Danh sách câu hỏi hiện có được echo lại cho chính lượt distill: đây là một phép GỘP LŨY TIẾN, nên
    // model phải thấy bản cũ mới giữ được thứ các lượt trước đã chắt — mất khối này là mất cả danh sách sau
    // đúng một lượt.
    [Fact]
    public async Task UpdateAndLoadAsync_EchoesTheExistingQuestions_ToTheDistillTurn()
    {
        var (project, ba) = await SeedAsync(turns: 2);
        var llm = new FakeLlm();

        await using var db = NewDb();
        var trackedProject = await db.Projects.FirstAsync(p => p.Id == project.Id);
        var trackedBa = await db.Agents.FirstAsync(a => a.Id == ba.Id);
        trackedProject.OpenQuestions = InterviewOutlookParser.SerializeOpenQuestions(new[]
        {
            new OpenQuestionEntry
            {
                Group = "Vòng đời & trạng thái",
                Text = "chưa rõ kết quả Complete dùng để chuyển bước nào"
            }
        });

        await NewSut(db, llm).UpdateAndLoadAsync(trackedProject, trackedBa, _model);

        Assert.Contains("Danh sách câu hỏi hiện có", llm.LastUserMessage, StringComparison.Ordinal);
        // Kèm nhãn nhóm: distiller phải giữ mục ở ĐÚNG nhóm, không phải đoán nhóm lần thứ hai. Và kèm số thứ
        // tự: bản vá trỏ tới câu cũ bằng đúng số này.
        Assert.Contains("#1 [Vòng đời & trạng thái] chưa rõ kết quả Complete", llm.LastUserMessage, StringComparison.Ordinal);
    }

    // ── Lượt distill trả BẢN VÁ (CoveragePatch) ──────────────────────────────────────────────────────
    //
    // Ca thật (E2E PTW Contractor Safety, 2026-12-05): bản ảnh chụp bắt model chép lại cả bản đồ lẫn mọi câu
    // hỏi ở mỗi lượt, output lớn dần tới khi vượt mốc ~60s mà gateway cắt kết nối, và từ đó không lượt
    // distill nào qua được nữa. Bản vá chỉ chở phần đổi; các test dưới chốt phần ráp ở đường ghi.

    private const string TwoRowMap =
        "- ★ Mục tiêu / bài toán: [RÕ] App cấp giấy phép làm việc cho nhà thầu.\n"
        + "- Vòng đời & trạng thái: [MỘT PHẦN] Giấy phép có trạng thái Nháp.";

    private static readonly string? TwoOpenQuestions = InterviewOutlookParser.SerializeOpenQuestions(new[]
    {
        new OpenQuestionEntry { Group = "Vòng đời & trạng thái", Text = "ở ứng dụng mới, giấy phép đi qua những trạng thái nào" },
        new OpenQuestionEntry { Group = "Quy mô sử dụng", Text = "mỗi ngày có khoảng bao nhiêu giấy phép" }
    });

    private async Task<(RequirementCoverageService.CoverageUpdate Coverage, FakeLlm Llm, Project Tracked)> PatchAsync(CoverageDistillDocument patch)
    {
        var (project, ba) = await SeedAsync(turns: 2, existingMap: CoverageMapFixture.Map(TwoRowMap), existingQuestions: TwoOpenQuestions);
        var llm = new FakeLlm { Structured = patch };

        await using var db = NewDb();
        var trackedProject = await db.Projects.FirstAsync(p => p.Id == project.Id);
        var trackedBa = await db.Agents.FirstAsync(a => a.Id == ba.Id);

        return (await NewSut(db, llm).UpdateAndLoadAsync(trackedProject, trackedBa, _model), llm, trackedProject);
    }

    // Dòng model không xuất được GIỮ NGUYÊN, dòng nó xuất thay nguyên dòng — và thứ tự không đổi.
    [Fact]
    public async Task APatchedRow_ReplacesOnlyThatRow_AndKeepsTheOthersInPlace()
    {
        var (coverage, _, _) = await PatchAsync(new CoverageDistillDocument
        {
            Items =
            {
                new CoverageMapEntry
                {
                    Key = "lifecycle", Label = "Vòng đời & trạng thái", Status = "RÕ",
                    Known = { "Giấy phép có trạng thái Nháp.", "Nháp → Chờ duyệt → Đã cấp / Bị từ chối." }
                }
            },
            Questions = { new CoverageQuestionChange { Id = 1, Status = OpenQuestionEntry.Answered, Answer = "Nháp → Chờ duyệt → Đã cấp" } }
        });

        var items = CoverageMapParser.Parse(coverage.Map);
        Assert.Equal(new[] { "Mục tiêu / bài toán", "Vòng đời & trạng thái" }, items.Select(x => x.Label));
        Assert.Equal(new[] { "App cấp giấy phép làm việc cho nhà thầu." }, items[0].Known);
        Assert.Equal("RÕ", items[1].Status);
        Assert.Equal(2, items[1].Known.Count);
    }

    // Câu cũ trỏ bằng #n: trường chữ để rỗng là giữ nguyên câu chữ + nhóm, chỉ trạng thái đổi. Câu không
    // nhắc tới thì còn nguyên, câu mới nối vào cuối.
    [Fact]
    public async Task AQuestionPatchedById_KeepsItsWording_AndUntouchedQuestionsSurvive()
    {
        var (coverage, _, _) = await PatchAsync(new CoverageDistillDocument
        {
            Questions =
            {
                new CoverageQuestionChange { Id = 1, Status = OpenQuestionEntry.Answered, Answer = "Nháp → Chờ duyệt → Đã cấp" },
                new CoverageQuestionChange { Group = "Luồng ngoại lệ", Text = "ở ứng dụng mới, giấy phép bị từ chối thì nhà thầu làm gì" }
            }
        });

        Assert.Equal(3, coverage.Questions.Count);
        var answered = coverage.Questions[0];
        Assert.False(answered.IsOpen);
        Assert.Equal("ở ứng dụng mới, giấy phép đi qua những trạng thái nào", answered.Text);
        Assert.Equal("Vòng đời & trạng thái", answered.Group);
        Assert.Equal("mỗi ngày có khoảng bao nhiêu giấy phép", coverage.Questions[1].Text);
        // Câu mới cũng qua phép chốt nhãn nhóm như mọi câu khác.
        Assert.Equal("Luồng ngoại lệ & trường hợp đặc biệt", coverage.Questions[2].Group);
    }

    // `dropped` là đường DUY NHẤT để bỏ một câu; số ngoài khoảng bị lờ đi — một con số bịa ra không xoá được
    // câu hỏi nào.
    [Fact]
    public async Task DroppedIds_RemoveOnlyTheQuestionsTheyPointAt()
    {
        var (coverage, _, _) = await PatchAsync(new CoverageDistillDocument { Dropped = { 2, 0, 7 } });

        Assert.Equal("ở ứng dụng mới, giấy phép đi qua những trạng thái nào", Assert.Single(coverage.Questions).Text);
    }

    // Bản vá không đổi dòng nào là câu trả lời HỢP LỆ khi đã có bản đồ: không thử lại, con trỏ vẫn dời.
    [Fact]
    public async Task AnEmptyPatch_OverAnExistingMap_IsASuccess()
    {
        var (coverage, llm, tracked) = await PatchAsync(new CoverageDistillDocument());

        Assert.Equal(1, llm.Calls);
        Assert.False(coverage.DistillFailed);
        Assert.Equal(2, tracked.CoverageHarvestedTurnCount);
        Assert.Equal(2, CoverageMapParser.Parse(coverage.Map).Count);
        Assert.Equal(2, coverage.Questions.Count);
    }

    // …còn ở lượt ĐẦU TIÊN (chưa có bản đồ) thì vẫn là hỏng: không có gì để vá lên.
    [Fact]
    public async Task AnEmptyPatch_WithNoMapYet_FailsOpen()
    {
        var (project, ba) = await SeedAsync(turns: 2);
        var llm = new FakeLlm { Structured = new CoverageDistillDocument() };

        await using var db = NewDb();
        var trackedProject = await db.Projects.FirstAsync(p => p.Id == project.Id);
        var trackedBa = await db.Agents.FirstAsync(a => a.Id == ba.Id);

        var coverage = await NewSut(db, llm).UpdateAndLoadAsync(trackedProject, trackedBa, _model);

        Assert.Equal(2, llm.Calls);
        Assert.True(coverage.DistillFailed);
        Assert.Equal(0, trackedProject.CoverageHarvestedTurnCount);
    }

    // Chưa có câu hỏi nào ⇒ không nhồi một tiêu đề rỗng vào prompt của mọi lượt chat.
    [Fact]
    public async Task UpdateAndLoadAsync_OmitsTheQuestionBlock_WhenThereIsNothingYet()
    {
        var (project, ba) = await SeedAsync(turns: 2);
        var llm = new FakeLlm();

        await using var db = NewDb();
        var trackedProject = await db.Projects.FirstAsync(p => p.Id == project.Id);
        var trackedBa = await db.Agents.FirstAsync(a => a.Id == ba.Id);

        await NewSut(db, llm).UpdateAndLoadAsync(trackedProject, trackedBa, _model);

        Assert.DoesNotContain("Danh sách câu hỏi hiện có", llm.LastUserMessage, StringComparison.Ordinal);
    }

    // Nhãn nhóm của một câu hỏi do MODEL điền, nhưng nó là đầu vào của ba chốt chặn TẤT ĐỊNH — nên nó
    // phải được chốt về đúng một trong 11 nhãn checklist NGAY Ở ĐƯỜNG GHI, chứ không để mỗi tầng đọc tự
    // đoán lấy. Model viết gọn ("Luồng ngoại lệ" cho «Luồng ngoại lệ & trường hợp đặc biệt») ⇒ vẫn khớp.
    [Fact]
    public async Task AGroupWrittenLoosely_IsSnappedToTheChecklistLabel()
    {
        var stored = await HarvestQuestionAsync(new OpenQuestionEntry
        {
            Group = "Luồng ngoại lệ",
            Text = "Chưa rõ đăng ký lại sau khi bị Reject"
        });

        var item = Assert.Single(InterviewOutlookParser.ParseOpenQuestions(stored));
        Assert.Equal("Luồng ngoại lệ & trường hợp đặc biệt", item.Group);
        Assert.Equal("Chưa rõ đăng ký lại sau khi bị Reject", item.Text);
    }

    // Nhãn model tự nghĩ ra không khớp nhóm nào ⇒ để RỖNG. Fail-open: mục vẫn nằm trong danh sách để BA
    // hỏi, chỉ không hạ được dòng bản đồ nào — guard không được phép hạ nhầm vì một nhãn vô nghĩa.
    [Fact]
    public async Task AGroupThatMatchesNothing_IsBlanked_ButTheQuestionSurvives()
    {
        var stored = await HarvestQuestionAsync(new OpenQuestionEntry
        {
            Group = "Tích hợp hệ thống ngoài",
            Text = "Chưa rõ nối với SAP kiểu gì"
        });

        var item = Assert.Single(InterviewOutlookParser.ParseOpenQuestions(stored));
        Assert.Equal(string.Empty, item.Group);
        Assert.Equal("Chưa rõ nối với SAP kiểu gì", item.Text);
    }

    // Mục ĐÃ TRẢ LỜI ở lại danh sách thay vì bị xoá: lượt distill chỉ thấy các lượt MỚI, nên một câu đã đóng
    // từ mười lượt trước mà biến mất khỏi đầu vào là một câu nó dựng lại y nguyên — và người dùng bị hỏi
    // lại điều họ đã nói. Nó phải ở lại DB, và phải KHÔNG được đọc thành một câu hỏi còn treo.
    [Fact]
    public async Task AnAnsweredQuestion_StaysStored_ButNeverCountsAsOpen()
    {
        var stored = await HarvestQuestionAsync(new OpenQuestionEntry
        {
            Group = "Quy trình hiện tại & điểm khó",
            Text = "các bước của quy trình Excel hiện tại",
            Status = OpenQuestionEntry.Answered,
            Answer = "mỗi tháng HR gửi file, mình lọc tay"
        });

        var item = Assert.Single(InterviewOutlookParser.ParseOpenQuestions(stored));
        Assert.False(item.IsOpen);
        Assert.Equal("mỗi tháng HR gửi file, mình lọc tay", item.Answer);
        // …và nó không được đi vào ngữ cảnh chat của BA, cũng không gắn vào dòng bản đồ nào.
        Assert.Empty(InterviewOutlookParser.ToText(new[] { item }));
    }

    // ── Trần độ dài của bản đồ (Cap) ─────────────────────────────────────────────────────────────────

    // Phép cắt cũ chia đôi trường dài nhất cho tới khi vừa trần, nên nó đẻ ra đúng những dòng người dùng
    // đọc thấy trên panel: một mẩu cụt giữa từ ("…mỗi nhân viên s"). Một mẩu như thế không rà được, mà
    // nhánh PHÁT LẠI của cổng readiness lại hỏi đúng một câu về nó.
    [Fact]
    public async Task UpdateAndLoadAsync_OverlongKnownItem_IsClippedAtAWordBoundary()
    {
        var word = "nhânviên ";
        var stored = await DistillAsync(new CoverageMapEntry
        {
            Label = "Mục tiêu / bài toán", Core = true, Status = "RÕ",
            Known = { string.Concat(Enumerable.Repeat(word, 200)).Trim() }
        });

        var known = Assert.Single(Assert.Single(CoverageMapParser.Parse(stored)).Known);
        Assert.EndsWith("nhânviên…", known, StringComparison.Ordinal);
        Assert.DoesNotContain("nhânviê…", known, StringComparison.Ordinal);
    }

    // Bản đồ quá trần thì BỎ NGUYÊN mẩu cũ nhất của dòng nhiều mẩu nhất, không xén mẩu nào giữa chừng —
    // và không bao giờ chạm dòng chỉ còn một mẩu, vì bỏ nó là xoá trắng phần đã ghi nhận của cả một nhóm.
    [Fact]
    public async Task UpdateAndLoadAsync_MapOverTheCap_DropsWholeItems_AndNeverEmptiesARow()
    {
        var filler = string.Concat(Enumerable.Repeat("dữ liệu nghiệp vụ ", 20)).Trim();
        var fat = new CoverageMapEntry { Label = "Mục tiêu / bài toán", Core = true, Status = "RÕ" };
        for (var i = 0; i < 40; i++)
            fat.Known.Add($"Ghi nhận {i}: {filler}");

        var slim = new CoverageMapEntry
        {
            Label = "Quy mô sử dụng", Status = "RÕ",
            Known = { $"Chỉ một mẩu duy nhất: {filler}" }
        };

        var items = CoverageMapParser.Parse(await DistillAsync(fat, slim));

        Assert.True(CoverageMapParser.Serialize(items).Length <= 8000);
        // Dòng một mẩu còn NGUYÊN VĂN: nó không phải chỗ để lấy chỗ trống.
        Assert.Equal(slim.Known, items[1].Known);
        // Dòng béo mất các mẩu CŨ NHẤT, các mẩu còn lại không bị xén.
        Assert.NotEmpty(items[0].Known);
        Assert.EndsWith($"Ghi nhận 39: {filler}", items[0].Known[^1], StringComparison.Ordinal);
        Assert.All(items[0].Known, k => Assert.DoesNotContain("…", k, StringComparison.Ordinal));
    }

    // Một lượt chắt lọc trả về mảng RỖNG cho một dòng đang đầy thì không ai thấy lỗi nào, chỉ có tiến độ
    // khai thác lặng lẽ mất một nhóm. CoverageKnownLossGuard đứng ĐẦU chuỗi guard của đường ghi cho đúng
    // ca đó; đây là chốt chặn cho chỗ nó được CẮM VÀO, còn ranh giới của nó ở CoverageKnownLossGuardTests.
    [Fact]
    public async Task UpdateAndLoadAsync_DistillWipesAKnownRow_KeepsWhatWasAlreadyRecorded()
    {
        var (project, ba) = await SeedAsync(turns: 2,
            existingMap: CoverageMapFixture.Map("- ★ Mục tiêu / bài toán: [RÕ] App quản lý khóa học bắt buộc."));
        var llm = new FakeLlm
        {
            Structured = new CoverageDistillDocument
            {
                Items = { new CoverageMapEntry { Label = "Mục tiêu / bài toán", Core = true, Status = "RÕ" } }
            }
        };

        await using var db = NewDb();
        var trackedProject = await db.Projects.FirstAsync(p => p.Id == project.Id);
        var trackedBa = await db.Agents.FirstAsync(a => a.Id == ba.Id);

        var coverage = await NewSut(db, llm).UpdateAndLoadAsync(trackedProject, trackedBa, _model);

        Assert.Equal(new[] { "App quản lý khóa học bắt buộc." },
            Assert.Single(CoverageMapParser.Parse(coverage.Map)).Known);
    }

    // Chạy MỘT lượt distill trả về đúng các dòng đưa vào, rồi trả bản đồ đã lưu.
    private async Task<string?> DistillAsync(params CoverageMapEntry[] entries)
    {
        var (project, ba) = await SeedAsync(turns: 2);
        var llm = new FakeLlm { Structured = new CoverageDistillDocument { Items = entries.ToList() } };

        await using var db = NewDb();
        var trackedProject = await db.Projects.FirstAsync(p => p.Id == project.Id);
        var trackedBa = await db.Agents.FirstAsync(a => a.Id == ba.Id);

        return (await NewSut(db, llm).UpdateAndLoadAsync(trackedProject, trackedBa, _model)).Map;
    }

    private async Task<string?> HarvestQuestionAsync(OpenQuestionEntry question)
    {
        var (project, ba) = await SeedAsync(turns: 2);
        var llm = new FakeLlm
        {
            Structured = new CoverageDistillDocument
            {
                Items = { new CoverageMapEntry { Label = "Mục tiêu / bài toán", Core = true, Status = "MỘT PHẦN", Known = { "app kho" } } },
                Questions =
                {
                    new CoverageQuestionChange
                    {
                        Group = question.Group, Text = question.Text, Status = question.Status, Answer = question.Answer
                    }
                }
            }
        };

        await using var db = NewDb();
        var trackedProject = await db.Projects.FirstAsync(p => p.Id == project.Id);
        var trackedBa = await db.Agents.FirstAsync(a => a.Id == ba.Id);

        await NewSut(db, llm).UpdateAndLoadAsync(trackedProject, trackedBa, _model);

        return (await NewDb().Projects.FirstAsync(p => p.Id == project.Id)).OpenQuestions;
    }

    private static ICOGenerator.Contracts.Requirements.CoverageMapItem Row(string? map, string labelPrefix) =>
        CoverageMapParser.Parse(map).First(x => x.Label.StartsWith(labelPrefix, StringComparison.Ordinal));

    private RequirementCoverageService NewSut(AppDbContext db, ILlmClient llm, InterviewJudge? judge = null)
    {
        var prompts = new StubPrompts();
        return new RequirementCoverageService(db, llm, prompts, new CoverageChecklist(prompts), judge);
    }

    // ==== LƯỢT TRỌNG TÀI cho danh sách câu hỏi tồn đọng ====
    //
    // Distiller được đính chính danh sách câu hỏi cũ, nên cách rẻ nhất để nó "hợp lệ" là chép lại nguyên câu
    // cũ — kể cả câu mà chính bản đồ vừa trả lời, câu rỗng nghĩa, câu tường thuật trạng thái. Nhận ra ba
    // thứ đó là phán quyết về NGHĨA của InterviewJudge (trước đây: tỷ lệ từ trùng sau khi bỏ một bảng hư từ
    // tiếng Việt, cộng hai bảng cụm). Các test dưới ghim cách service THI HÀNH phán quyết.

    private const string RulesAnsweredButStillAsked =
        "- ★ Mục tiêu / bài toán: [RÕ] Quản lý JD.\n"
        + "- Quy tắc nghiệp vụ & ràng buộc: [RÕ] Mã JD là duy nhất. còn thiếu: mã JD có được trùng nhau không\n"
        + "- Quy mô sử dụng: [MỘT PHẦN] Một nhà máy. còn thiếu: áng chừng bao nhiêu người dùng";

    private async Task<RequirementCoverageService.CoverageUpdate> DistillWithJudgeAsync(
        string bullets, StubInterviewJudge? judge, string? existingMap = null, string? existingQuestions = null, int turns = 2)
    {
        var (project, ba) = await SeedAsync(turns, existingMap, existingQuestions: existingQuestions);
        var llm = new FakeLlm { Reply = CoverageMapFixture.DistillReply(bullets) };

        await using var db = NewDb();
        var trackedProject = await db.Projects.FirstAsync(p => p.Id == project.Id);
        var trackedBa = await db.Agents.FirstAsync(a => a.Id == ba.Id);
        return await NewSut(db, llm, judge).UpdateAndLoadAsync(trackedProject, trackedBa, _model);
    }

    // Câu trọng tài loại biến mất TRƯỚC khi CoveragePendingGuard chạy: dòng [RÕ] chỉ còn vướng đúng câu hỏi
    // đã chết đó thì GIỮ [RÕ]. Đây là lý do lượt trọng tài phải nằm ở đường ghi này — phán sau khi dòng đã
    // bị hạ thì không lớp nào được phép nâng nó lên lại, và buổi phỏng vấn kẹt ở đúng vòng lặp câu hỏi chết.
    [Fact]
    public async Task AQuestionTheJudgeRejects_IsDropped_BeforeItCanDowngradeItsRow()
    {
        var judge = new StubInterviewJudge
        {
            Coverage = new CoverageQuestionVerdict
            {
                Drop = { Answered(1, "Mã JD là duy nhất") }
            }
        };

        var coverage = await DistillWithJudgeAsync(RulesAnsweredButStillAsked, judge, existingQuestions: StillAskedBefore);

        Assert.Equal(1, judge.CoverageCalls);
        Assert.Equal(new[] { "mã JD có được trùng nhau không", "áng chừng bao nhiêu người dùng" },
            judge.LastOpenQuestions.Select(q => q.Text));
        Assert.Equal("áng chừng bao nhiêu người dùng", Assert.Single(coverage.Questions).Text);
        Assert.Equal("RÕ", Row(coverage.Map, "Quy tắc nghiệp vụ").Status);
    }

    // ==== "answered" phải qua HAI cửa: câu CHÉP LẠI từ lượt trước + bằng chứng CÓ THẬT ở dòng được phép ====
    //
    // Ca thật (dự án quản lý locker, 2026-11-20): người dùng xin thêm màn hình quản lý Tòa nhà/Khu vực,
    // distiller viết MỚI hai câu đúng chỗ — trọng tài xoá cả hai ("answered" dựa vào một mẩu nói về thông
    // tin của TỦ, "not-a-question" cho một câu hỏi thật), và cổng rơi về câu phát lại "còn chỗ nào chưa
    // đúng không?".

    private const string LockerCatalogs =
        "- Đối tượng người dùng & vai trò: [RÕ] Về sau khi có tủ mới hoặc cần sửa thông tin tủ, chỉ FCM thêm/sửa trong app.\n"
        + "- Dữ liệu / danh mục chính: [MỘT PHẦN] Tòa nhà và Khu vực là hai danh mục riêng, thêm/sửa/xoá trên màn hình riêng. "
        + "còn thiếu: ai được thêm, sửa và xóa Tòa nhà và Khu vực\n"
        + "- Quy tắc nghiệp vụ & ràng buộc: [MỘT PHẦN] Tòa nhà và Khu vực được phép xóa. "
        + "còn thiếu: khi xóa một Tòa nhà mà đang có tủ thuộc về nó, app xử lý thế nào";

    private static readonly string? StillAskedBefore = CoverageMapFixture.StoredQuestions(RulesAnsweredButStillAsked);

    private static CoverageQuestionDrop Answered(int question, params string[] evidence) =>
        new() { Question = question, Reason = CoverageQuestionDrop.Answered, Evidence = evidence.ToList() };

    // Câu distiller vừa viết MỚI ở lượt này không phải câu hỏi chết: "answered" không xoá được nó, kể cả
    // khi trọng tài trích một mẩu có thật của một dòng [RÕ].
    [Fact]
    public async Task AFreshlyWrittenQuestion_SurvivesAnAnsweredVerdict()
    {
        var judge = new StubInterviewJudge
        {
            Coverage = new CoverageQuestionVerdict
            {
                Drop = { Answered(1, "chỉ FCM thêm/sửa trong app") }
            }
        };

        var coverage = await DistillWithJudgeAsync(LockerCatalogs, judge);

        Assert.Contains(coverage.Questions, q => q.Text == "ai được thêm, sửa và xóa Tòa nhà và Khu vực");
        Assert.Equal(2, coverage.Questions.Count);
    }

    // Hai lý do nói về CHÍNH câu chữ (hollow, not-a-question) không có gì để đối chiếu nên vẫn xoá được câu
    // mới — đó là chỗ một model trọng tài mạnh (model BA) gánh, không phải code.
    [Fact]
    public async Task AFreshlyWrittenQuestion_IsStillDroppedForAShapeReason()
    {
        var judge = new StubInterviewJudge
        {
            Coverage = new CoverageQuestionVerdict
            {
                Drop = { new CoverageQuestionDrop { Question = 2, Reason = CoverageQuestionDrop.NotAQuestion } }
            }
        };

        var coverage = await DistillWithJudgeAsync(LockerCatalogs, judge);

        Assert.Equal("ai được thêm, sửa và xóa Tòa nhà và Khu vực", Assert.Single(coverage.Questions).Text);
    }

    // Câu CHÉP LẠI mà trọng tài không chỉ tay được vào câu trả lời — bỏ trống, trích một câu không có trong
    // bản đồ, hoặc trích từ một nhóm [MỘT PHẦN] khác — thì GIỮ.
    [Theory]
    [InlineData("")]
    [InlineData("mã JD không bao giờ trùng")]
    [InlineData("Một nhà máy")]
    [InlineData("Mã JD là duy nhất|mã JD không bao giờ trùng")]
    public async Task ACarriedOverQuestion_SurvivesAnAnsweredVerdictWithoutGroundedEvidence(string evidence)
    {
        var judge = new StubInterviewJudge
        {
            Coverage = new CoverageQuestionVerdict
            {
                Drop = { Answered(1, evidence.Split('|', StringSplitOptions.RemoveEmptyEntries)) }
            }
        };

        var coverage = await DistillWithJudgeAsync(RulesAnsweredButStillAsked, judge, existingQuestions: StillAskedBefore);

        Assert.Equal(2, coverage.Questions.Count);
    }

    // Bằng chứng từ một dòng [RÕ] KHÁC nhóm vẫn hợp lệ (luật nguồn thứ hai của prompt), và đối chiếu bỏ qua
    // khác biệt hoa/thường, khoảng trắng, ký hiệu đầu dòng mà model hay chép kèm.
    [Fact]
    public async Task ACarriedOverQuestion_IsDropped_WhenTheEvidenceComesFromAClearRow()
    {
        const string bullets =
            "- ★ Mục tiêu / bài toán: [RÕ] Quản lý JD cho hai phòng ban.\n"
            + "- Quy mô sử dụng: [MỘT PHẦN] Một nhà máy. còn thiếu: dùng cho mấy phòng ban";
        var judge = new StubInterviewJudge
        {
            Coverage = new CoverageQuestionVerdict { Drop = { Answered(1, "·  quản lý JD   cho hai phòng ban.") } }
        };

        var coverage = await DistillWithJudgeAsync(bullets, judge, existingQuestions: CoverageMapFixture.StoredQuestions(bullets));

        Assert.Empty(coverage.Questions);
    }

    // Đối chứng: không có trọng tài (hoặc trọng tài lỗi ⇒ phán quyết rỗng) thì không câu nào bị xoá, và bất
    // biến trung tâm lại thắng — dòng còn câu hỏi MỞ bị hạ. Fail-open: đúng hành vi trước khi có lớp này.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithoutAVerdict_NothingIsDropped_AndTheRowIsDowngraded(bool emptyVerdict)
    {
        var coverage = await DistillWithJudgeAsync(RulesAnsweredButStillAsked, emptyVerdict ? new StubInterviewJudge() : null);

        Assert.Equal(2, coverage.Questions.Count);
        Assert.Equal("MỘT PHẦN", Row(coverage.Map, "Quy tắc nghiệp vụ").Status);
    }

    // Phán quyết đọc theo kiểu KHÔNG TIN: số thứ tự ngoài khoảng hoặc lý do lạ thì bỏ qua mục đó — một con
    // số model bịa ra không được phép xoá một câu hỏi còn sống.
    [Fact]
    public async Task AVerdictWithAnUnknownReasonOrIndex_IsIgnored()
    {
        var judge = new StubInterviewJudge
        {
            Coverage = new CoverageQuestionVerdict
            {
                Drop =
                {
                    new CoverageQuestionDrop { Question = 1, Reason = "không quan trọng" },
                    new CoverageQuestionDrop { Question = 0, Reason = CoverageQuestionDrop.Hollow },
                    new CoverageQuestionDrop { Question = 9, Reason = CoverageQuestionDrop.Hollow }
                }
            }
        };

        var coverage = await DistillWithJudgeAsync(RulesAnsweredButStillAsked, judge);

        Assert.Equal(2, coverage.Questions.Count);
    }

    // Trọng tài chỉ được đưa những câu guard CÓ QUYỀN xoá: câu của nhóm không-hỏi (đằng nào cũng bị
    // xoá) và câu mang cụm tái mở (không bao giờ được xoá) không tốn token của nó — và trọng tài đọc phần
    // HỎI THẬT, đã lược ghi chú máy.
    [Fact]
    public async Task TheJudge_OnlySeesQuestionsTheGuardMayDrop()
    {
        var judge = new StubInterviewJudge();
        var reopened = $"{AskedQuestionHistory.ReopenNote}. Các trạng thái của JD gồm những gì";
        var bullets = "- Thông báo / nhắc nhở: [MỘT PHẦN] Email nhắc. còn thiếu: ai nhận email\n"
                      + $"- Vòng đời & trạng thái: [MỘT PHẦN] Có Draft. còn thiếu: {reopened}\n"
                      + "- Quy mô sử dụng: [MỘT PHẦN] Một nhà máy. còn thiếu: áng chừng bao nhiêu người dùng";

        var coverage = await DistillWithJudgeAsync(bullets, judge);

        Assert.Equal("áng chừng bao nhiêu người dùng", Assert.Single(judge.LastOpenQuestions).Text);
        Assert.Contains(coverage.Questions, q => q.Text == reopened);
    }

    // Không còn câu hỏi nào để phán ⇒ không gọi. Và đường SỬA CHỮA (không có lượt mới) cũng không gọi: cả
    // bản đồ lẫn danh sách đều là bản đã được phán ở lượt chúng ra đời.
    [Fact]
    public async Task TheJudge_IsNotCalled_WhenTheDistillLeftNoOpenQuestion()
    {
        var judge = new StubInterviewJudge();

        await DistillWithJudgeAsync("- ★ Mục tiêu / bài toán: [RÕ] Quản lý JD.", judge);

        Assert.Equal(0, judge.CoverageCalls);
    }

    [Fact]
    public async Task TheJudge_IsNotCalled_OnTheRepairPath()
    {
        var judge = new StubInterviewJudge();

        await DistillWithJudgeAsync(
            RulesAnsweredButStillAsked, judge, turns: 0,
            existingMap: CoverageMapFixture.Map(RulesAnsweredButStillAsked),
            existingQuestions: InterviewOutlookParser.SerializeOpenQuestions(CoverageMapFixture.Questions(RulesAnsweredButStillAsked)));

        Assert.Equal(0, judge.CoverageCalls);
    }

    private async Task<(Project Project, Agent Ba)> SeedAsync(int turns, string? existingMap = null, int harvestedTurnCount = 0, string? existingQuestions = null)
    {
        var ba = new Agent { Id = Guid.NewGuid(), AiModelId = _model.Id };
        var project = new Project
        {
            Id = Guid.NewGuid(),
            Name = "P",
            RequirementCoverageMap = existingMap,
            OpenQuestions = existingQuestions,
            CoverageHarvestedTurnCount = harvestedTurnCount
        };

        await using var db = NewDb();
        db.Agents.Add(ba);
        db.Projects.Add(project);
        var baseTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (var i = 0; i < turns; i++)
        {
            db.AgentConversations.Add(new AgentConversation
            {
                ProjectId = project.Id,
                AgentId = ba.Id,
                Role = i % 2 == 0 ? "user" : "assistant",
                Message = $"turn-{i}",
                CreatedAt = baseTime.AddSeconds(i)
            });
        }
        await db.SaveChangesAsync();
        return (project, ba);
    }

    private AppDbContext NewDb() => new(_options, new PassthroughApiKeyProtector());

    public void Dispose() => _connection.Dispose();

    // Fake ILlmClient: chỉ phục vụ đường gộp bản đồ (ChatWithLogAsync). Đếm số lần gọi và trả/đẩy lỗi theo cấu hình.
    private sealed class FakeLlm : ILlmClient
    {
        public int Calls;
        public string Reply = CoverageMapFixture.DistillReply("- ★ Mục tiêu / bài toán: [RÕ] App quản lý kho.");
        public bool Fail;

        // Text của lượt user cuối (chính là khối hội thoại được gộp) để test soi xem gợi ý có được đính kèm không.
        public string? LastUserMessage;

        public Task<LlmCallResult> ChatWithLogAsync(AiModel model, List<ChatMessage> messages, ModelCallLogContext logContext, Action<string>? onToken = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            LastUserMessage = messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text;
            return Task.FromResult(new LlmCallResult
            {
                IsSuccess = !Fail,
                Content = Fail ? string.Empty : Reply,
                ErrorMessage = Fail ? "boom" : null
            });
        }

        // Lượt distill bản đồ đi qua đường structured output. Trả Value null ⇒ service parse Content như
        // văn xuôi, nên Reply của từng test vẫn là bản đồ dạng text và các assert giữ nguyên ý nghĩa.
        // Structured != null ⇒ đi đường structured output THẬT (model nhận response_format); null ⇒ service
        // parse Content như văn xuôi, đường lùi cho model không nhận response_format.
        public CoverageDistillDocument? Structured;

        public Task<(LlmCallResult Result, T? Value)> ChatStructuredAsync<T>(AiModel model, List<ChatMessage> messages, ModelCallLogContext logContext, Action<string>? onToken = null, CancellationToken cancellationToken = default) where T : class
            => Task.FromResult((ChatWithLogAsync(model, messages, logContext, onToken, cancellationToken).Result, Structured as T));
    }

    // Prompt bao phủ THẬT: phép chốt nhãn nhóm (Canonicalize) chạy trên đúng 11 nhãn mà production bóc ra
    // từ file này, không phải một danh sách chép tay trong test.
    private sealed class StubPrompts : PromptTemplateService
    {
        public StubPrompts() : base(null!) { }

        public override string Get(string relativePath)
        {
            var relative = relativePath.Replace('/', Path.DirectorySeparatorChar);

            var fromBin = Path.Combine(AppContext.BaseDirectory, "Prompts", relative);
            if (File.Exists(fromBin))
                return File.ReadAllText(fromBin);

            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Prompts", relative)))
                dir = dir.Parent;

            Assert.NotNull(dir);
            return File.ReadAllText(Path.Combine(dir!.FullName, "Prompts", relative));
        }
    }
}
