using System.Text.Json;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Domain.Enums;
using ICOGenerator.Services.Llm;
using ICOGenerator.Services.Prompts;
using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Organization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using ICOGenerator.Tests;
using ICOGenerator.Services.Learning;
using ICOGenerator.Services.Requirements.Chat;
using ICOGenerator.Services.Requirements.Coverage;
using ICOGenerator.Services.Requirements.Interview;
using ICOGenerator.Services.Requirements.Maps;
using ICOGenerator.Services.Requirements.Sources;
using ICOGenerator.Services.Llm.CallLogs;

namespace ICOGenerator.Tests.Requirements;

// KHÔNG HỎI LẠI ĐIỀU NGƯỜI DÙNG VỪA TRẢ LỜI — ở mức lượt chat, không chỉ ở prompt.
//
// Bệnh gốc: bản đồ bao phủ là thứ DUY NHẤT dẫn dắt lượt hỏi, mà nó chỉ có độ phân giải theo NHÓM. Một
// dòng chưa đạt chuẩn [RÕ] (chuẩn cố ý khắt khe) đồng nghĩa "ưu tiên hỏi nhóm này", và vì mỗi câu hỏi
// của lượt gộp được gắn `group` = tên dòng bản đồ, model phát lại đúng câu hỏi mở đầu của nhóm đó —
// người dùng vừa trả lời xong đã bị hỏi lại nguyên văn, chip gợi ý chính là câu họ vừa gõ. Cùng triệu
// chứng khi lượt chắt lọc bản đồ hỏng (fail-open giữ bản cũ): cả cụm câu hỏi lượt trước được phát lại.
//
// Prompt đã cấm, nhưng prompt chỉ định hướng. Các bất biến dưới đây mới là cái phanh.
public class BAChatRepeatedQuestionTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly AiModel _model = new() { Id = Guid.NewGuid(), ModelId = "test" };
    private readonly Guid _projectId = Guid.NewGuid();
    private readonly Guid _baId = Guid.NewGuid();

    private const string AskedRoles = "Ai sẽ sử dụng app này và vai trò của họ?";
    private const string AskedNotify = "Khi có nhân viên đạt 11 giờ, cách thức nhắc nhở và hành động tiếp theo ra sao?";

    // Câu MỞ xin một lời KỂ: theo luật "câu mở thì KHÔNG chip" nên lượt lưu nó không có gợi ý nào.
    private const string AskedStory =
        "Anh/chị kể giúp mình một lần gần nhất khi tạo và gán một JD cho nhân viên: bắt đầu từ đâu, "
        + "làm những bước nào, và ai tham gia vào quy trình đó?";

    // Bản đồ mà lượt chắt lọc (fake) trả về ở mọi test: hai nhóm người dùng VỪA trả lời vẫn bị giữ
    // [MỘT PHẦN] — đúng tình huống đã đẻ ra bệnh, vì đó là lúc prompt bảo BA "ưu tiên hỏi nhóm này".
    private static readonly string PartialMap =
        CoverageMapFixture.DistillReply("- ★ Mục tiêu / bài toán: [RÕ] hiển thị nhân viên làm quá 11 giờ.\n"
        + "- ★ Đối tượng người dùng & vai trò: [MỘT PHẦN] còn thiếu: quan hệ cấp trên của các vai trò\n"
        + "- Thông báo / nhắc nhở: [MỘT PHẦN] còn thiếu: khi nào thì gọi");

    public BAChatRepeatedQuestionTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;

        using var db = NewDb();
        db.Database.EnsureCreated();
        db.AiModels.Add(_model);
        db.Agents.Add(new Agent { Id = _baId, RoleKey = AgentRoleKey.BusinessAnalyst, AiModelId = _model.Id });
        db.Projects.Add(new Project { Id = _projectId, Name = "P", Description = "app giờ làm việc" });
        db.SaveChanges();
    }

    [Fact]
    public async Task RepeatedQuestionsAreDroppedFromTheBatch_OnlyTheNewOneSurvives()
    {
        await SeedAnsweredBatchAsync();

        // Lượt "xác nhận lại" kinh điển: hai câu cũ nguyên văn + một câu thật sự mới.
        var llm = new FakeLlm(PartialMap)
        {
            ChatReply = new BAChatReply
            {
                Message = "Cảm ơn bạn. Dưới đây là 3 câu xác nhận:",
                Questions = new List<BAChatQuestion>
                {
                    new() { Group = "Đối tượng người dùng & vai trò", Question = "Ai sẽ dùng app và vai trò của họ?", Suggestions = new List<string> { "Phòng bảo vệ", "Phòng nhân sự" } },
                    new() { Group = "Thông báo / nhắc nhở", Question = AskedNotify, Suggestions = new List<string> { "Gọi điện", "Gọi manager" } },
                    new() { Group = "Quy mô sử dụng", Question = "Áng chừng bao nhiêu nhân viên trong nhà máy?", Suggestions = new List<string> { "Dưới 500", "Trên 500" } }
                }
            }
        };

        // Câu 2 là câu cũ NGUYÊN VĂN, câu 1 là câu cũ đã rụng vài chữ ("sử dụng app này" → "dùng app"). Cả
        // hai đều đã được trả lời — "đã trả lời chưa" là chuyện của NGHĨA, nên khi trọng tài có mặt thì
        // phán quyết của nó là nguồn duy nhất, kể cả cho câu trùng nguyên văn.
        var judge = new StubInterviewJudge { Turn = new TurnJudgeVerdict { RepeatsJudged = true, Repeats = { 1, 2 } } };

        await using var db = NewDb();
        var result = await NewSut(db, llm, judge).ChatAsync(_projectId, "Phòng bảo vệ xem dashboard, phòng nhân sự xem history");

        Assert.Equal(ChatWithBAResult.Ok, result.Status);
        // Trọng tài được đưa đúng sổ "đã hỏi" — gom theo LƯỢT, kèm câu người dùng đáp — và đúng ba câu của
        // lượt, theo thứ tự.
        Assert.Equal(new[] { AskedRoles, AskedNotify }, judge.LastAskedBefore);
        var askedTurn = Assert.Single(judge.LastAskedTurns);
        Assert.Contains(askedTurn.Replies, r => r.Contains("Gọi điện cho nhân viên", StringComparison.Ordinal));
        Assert.Contains(askedTurn.Replies, r => r.Contains("Phòng bảo vệ xem dashboard", StringComparison.Ordinal));
        Assert.Equal(3, judge.LastTurnQuestions.Count);
        // Còn đúng một câu MỚI ⇒ hạ về đường một-câu: câu hỏi lên thẳng nội dung lượt, gợi ý riêng của nó
        // được nâng lên làm chip. Người dùng không thấy bóng dáng nào của hai câu cũ.
        Assert.Empty(result.Questions);
        Assert.Equal("Áng chừng bao nhiêu nhân viên trong nhà máy?", result.Reply);
        Assert.Equal(new[] { "Dưới 500", "Trên 500" }, result.Suggestions);
        Assert.DoesNotContain("vai trò của họ", result.Reply);

        var saved = await LastAssistantTurnAsync();
        Assert.Equal("Áng chừng bao nhiêu nhân viên trong nhà máy?", saved.Message);
        Assert.Empty(ConversationTurnRenderer.ParseQuestions(saved.Questions));
    }

    [Fact]
    public async Task WhenEveryQuestionIsARepeat_TheTurnBecomesTheDeterministicFollowUp()
    {
        await SeedAnsweredBatchAsync();

        var llm = new FakeLlm(PartialMap)
        {
            ChatReply = new BAChatReply
            {
                Message = "Cảm ơn bạn. Mình xác nhận lại mấy điểm sau:",
                Questions = new List<BAChatQuestion>
                {
                    new() { Group = "Đối tượng người dùng & vai trò", Question = AskedRoles, Suggestions = new List<string> { "Phòng bảo vệ" } },
                    new() { Group = "Thông báo / nhắc nhở", Question = AskedNotify, Suggestions = new List<string> { "Gọi điện" } }
                }
            }
        };

        await using var db = NewDb();
        var result = await NewSut(db, llm).ChatAsync(_projectId, "Phòng bảo vệ xem dashboard, phòng nhân sự xem history");

        // Không im lặng và không để lại câu dẫn cụt ("Mình xác nhận lại mấy điểm sau:" mà chẳng có điểm
        // nào): lượt được thay bằng bước kế tiếp suy TẤT ĐỊNH từ bản đồ — hỏi ĐÚNG phần còn thiếu của
        // dòng ★ cốt lõi đang treo, và chỉ MỘT chỗ (chỗ còn lại để dành lượt sau, không hỏi dồn).
        Assert.Empty(result.Questions);
        Assert.DoesNotContain("xác nhận lại mấy điểm sau", result.Reply);
        Assert.Contains("quan hệ cấp trên của các vai trò", result.Reply);
        Assert.DoesNotContain("khi nào thì gọi", result.Reply);

        // …và lượt đó KHÔNG đọc sổ sách của hệ thống ra màn hình: không nhãn nhóm, không đếm nhóm còn lại.
        Assert.DoesNotContain("nhóm", result.Reply, StringComparison.OrdinalIgnoreCase);

        var saved = await LastAssistantTurnAsync();
        Assert.Equal(result.Reply, saved.Message);
    }

    [Fact]
    public async Task ASingleQuestionTurnThatRepeatsIsReplacedToo()
    {
        await SeedAnsweredBatchAsync();

        var llm = new FakeLlm(PartialMap)
        {
            ChatReply = new BAChatReply
            {
                Message = AskedRoles,
                Suggestions = new List<string> { "Phòng bảo vệ", "Phòng nhân sự" }
            }
        };

        await using var db = NewDb();
        var result = await NewSut(db, llm).ChatAsync(_projectId, "Phòng bảo vệ xem dashboard, phòng nhân sự xem history");

        Assert.NotEqual(AskedRoles, result.Reply);
        Assert.Contains("quan hệ cấp trên của các vai trò", result.Reply);
        Assert.DoesNotContain("Đối tượng người dùng & vai trò", result.Reply);
    }

    // CÂU MỞ (xin một lời KỂ) là loại câu đắt nhất của buổi phỏng vấn và cũng là loại KHÔNG có chip —
    // trước đây đúng vì thế mà nó không bao giờ vào sổ "đã hỏi", nên phanh không có gì để so và BA phát
    // lại được nguyên văn. Ca thật (dự án JD Libary, lượt 2 và lượt 4): cùng một câu xin kể quy trình
    // tạo/gán JD hỏi hai lượt liền, người dùng đáp "mình nói ở trên rồi đó".
    [Fact]
    public async Task AnOpenStorytellingQuestionIsRememberedToo_AndNeverAskedTwice()
    {
        await SeedAskedOpenQuestionAsync();

        var llm = new FakeLlm(PartialMap)
        {
            ChatReply = new BAChatReply { Message = AskedStory, OpenEnded = true }
        };

        await using var db = NewDb();
        var result = await NewSut(db, llm).ChatAsync(_projectId, "mình nói ở trên rồi đó");

        Assert.NotEqual(AskedStory, result.Reply);
        Assert.DoesNotContain("một lần gần nhất", result.Reply);
        // Thay bằng bước kế tiếp suy TẤT ĐỊNH từ bản đồ — không im lặng, không câu dẫn cụt.
        Assert.Contains("quan hệ cấp trên của các vai trò", result.Reply);
    }

    // Ca thật (dự án JD Libary 4, lượt 16 → 20), và là chỗ phanh này câm ở đúng lúc prompt làm ĐÚNG nhất:
    // "QUY TẮC PHÁT LẠI" bắt BA chép lại điều đã ghi nhận trước khi hỏi, nên mỗi lượt hỏi một câu mang theo
    // một đoạn phát lại KHÁC nhau (nó chép lời người dùng vừa nói). So cả `Message` thì hai lượt hỏi CÙNG
    // một câu vẫn lệch nhau vì hai đoạn phát lại lệch nhau — lượt 20 lọt qua, hỏi lại nguyên câu của lượt
    // 16 kèm một chip chép lại đúng câu trả lời người dùng vừa gõ ở lượt 19.
    [Fact]
    public async Task ARepeatHiddenBehindItsRecapPreamble_IsStillCaught()
    {
        await SeedAskedWithRecapAsync();

        var llm = new FakeLlm(PartialMap)
        {
            ChatReply = new BAChatReply
            {
                Message = "Cảm ơn anh/chị! Mình đã ghi nhận: JD đã được HoD approve thì không sửa trực tiếp "
                    + "được, muốn chỉnh sửa thì phải upgrade version (giữ nguyên mã JD cũ, tăng version 1, 2, "
                    + "3...) và version mới phải trải qua quy trình approve lại từ đầu. Mình còn một điểm cần "
                    + "làm rõ: khi JD đã available và được gán cho nhân viên, nếu cần chỉnh sửa thì xử lý thế nào?",
                Suggestions = new List<string> { "Upgrade version và duyệt lại từ đầu", "Sửa bất kỳ lúc nào" }
            }
        };

        // Đoạn phát lại đứng trước làm hai lượt lệch nhau từng chữ ⇒ lưới khớp nguyên văn không thấy. Nhận
        // ra "vẫn là câu cũ" là phán quyết của trọng tài; lượt một câu là câu số 1.
        var judge = new StubInterviewJudge { Turn = new TurnJudgeVerdict { RepeatsJudged = true, Repeats = { 1 } } };

        await using var db = NewDb();
        var result = await NewSut(db, llm, judge).ChatAsync(_projectId, "Upgrade version và duyệt lại từ đầu");

        Assert.DoesNotContain("nếu cần chỉnh sửa thì xử lý thế nào", result.Reply, StringComparison.Ordinal);
        // Thay bằng bước kế tiếp suy TẤT ĐỊNH từ bản đồ — không im lặng, không câu dẫn cụt.
        Assert.Contains("quan hệ cấp trên của các vai trò", result.Reply, StringComparison.Ordinal);
    }

    // CA THẬT (dự án Locker management 7 — AI Call Log BAChat 2026-11-11 09:04 UTC): model trả một nhịp
    // TÓM TẮT KIỂM CHỨNG hợp lệ (`summaryCheck: true`, hai chip), nhưng câu xin gật ở cuối trùng 9/10 từ
    // với câu chốt một kịch bản KHÁC ba lượt trước. Phanh coi cả bản tóm tắt là hỏi lại và thay nó bằng
    // câu chặn dựng sẵn của cổng: người dùng mất một lượt bấm-một-nút, nhận về một khối chữ không có chip
    // — và AI Call Logs thì ghi một response khác hẳn thứ trên màn hình.
    [Fact]
    public async Task ASummaryCheck_IsNotBlockedByAnEarlierConfirmationWithTheSameNodSentence()
    {
        await using (var seed = NewDb())
        {
            var baseTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            seed.AgentConversations.Add(new AgentConversation
            {
                ProjectId = _projectId,
                AgentId = _baId,
                Role = "assistant",
                Message = "Cảm ơn anh/chị. Mình chốt vậy nhé: nhân viên chọn khu vực mong muốn khi xin tủ; khi "
                    + "yêu cầu tới FCM, FCM có thể chọn tủ trống trong khu vực đó hoặc chọn tủ ở khu vực khác. "
                    + "Anh/chị xác nhận đúng cách hiểu này không ạ?",
                Suggestions = "[\"Đúng như vậy\",\"Không, mình muốn khác\"]",
                CreatedAt = baseTime
            });
            seed.AgentConversations.Add(new AgentConversation
            {
                ProjectId = _projectId,
                AgentId = _baId,
                Role = "user",
                Message = "Đúng như vậy",
                CreatedAt = baseTime.AddSeconds(1)
            });
            await seed.SaveChangesAsync();
        }

        const string summary =
            "Cảm ơn anh/chị. Mình tóm tắt lại cách hiểu các ý chính để anh/chị kiểm tra: nhân viên xin tủ "
            + "qua quản lý trực tiếp duyệt rồi FCM duyệt và cấp tủ; tủ vĩnh viễn hoặc tạm thời; từ chối ở bất "
            + "kỳ bước nào thì hủy hẳn; trạng thái tủ Available, Inused, Damaged. Anh/chị xác nhận cách hiểu "
            + "này đúng chưa ạ?";
        var llm = new FakeLlm(PartialMap)
        {
            ChatReply = new BAChatReply
            {
                Message = summary,
                Suggestions = new List<string> { "Đúng rồi, tiếp tục", "Tôi muốn sửa lại" },
                SummaryCheck = true
            }
        };

        await using var db = NewDb();
        var result = await NewSut(db, llm).ChatAsync(_projectId, "Không còn trường hợp nào khác");

        // Bản tóm tắt lên màn hình nguyên vẹn, kèm đủ hai chip — không bị đổi thành câu chặn của cổng.
        Assert.Equal(summary, result.Reply);
        Assert.Equal(new[] { "Đúng rồi, tiếp tục", "Tôi muốn sửa lại" }, result.Suggestions);
        Assert.DoesNotContain("quan hệ cấp trên của các vai trò", result.Reply, StringComparison.Ordinal);
    }

    // CA THẬT (dự án quản lý khóa học bắt buộc — AI Call Log BAChat 2026-09-01, lượt 38 và lượt cuối).
    // Hai lỗ hổng chồng lên nhau, và đây là chỗ chúng gặp nhau:
    //   1. Câu hỏi KHÔNG chip và không mang cụm xin-kể ⇒ cờ "câu mở" không bật ⇒ phanh không chạy lần
    //      nào, dù câu đó vẫn được ghi vào sổ "đã hỏi". Gần một nửa số lượt của buổi đó có hình dạng này.
    //   2. Kể cả khi chạy, phép thử tương đồng cũng hụt: model giữ nguyên khung câu VÉT và chỉ thay vế
    //      liệt kê bằng chính câu trả lời vừa nhận (bao phủ 0.75 / Jaccard 0.52 — dưới cả hai ngưỡng).
    [Fact]
    public async Task AChiplessSweepQuestion_IsCaught_EvenWhenTheExampleListChanged()
    {
        await SeedAskedSweepQuestionAsync();

        var llm = new FakeLlm(PartialMap)
        {
            ChatReply = new BAChatReply
            {
                Message = "Cảm ơn anh/chị. Mình đã ghi nhận: khi còn 1 tháng nữa là hết hạn hiệu lực thì gửi "
                    + "mail nhắc nhở, và cứ cách 1 tuần gửi 1 lần cho đến khi nhân viên hoàn thành khóa học đó. "
                    + "Vậy mình còn một điểm cần làm rõ về các trường hợp đặc biệt khác: ngoài việc nhân viên "
                    + "nghỉ việc và chuyển vai trò, còn có trường hợp nào khác cần xử lý không? Ví dụ như khóa "
                    + "học bị hủy, hay nhân viên chuyển phòng ban..."
            }
        };

        var judge = new StubInterviewJudge { Turn = new TurnJudgeVerdict { RepeatsJudged = true, Repeats = { 1 } } };

        await using var db = NewDb();
        var result = await NewSut(db, llm, judge).ChatAsync(
            _projectId, "khi thời hạn hiệu lực còn 1 tháng thì gửi mail nhắc nhở, và cứ cách 1 tuần gửi 1 lần");

        // Câu KHÔNG chip vẫn được đem cho trọng tài xét — đúng lỗ hổng (1) ở trên.
        Assert.Equal(1, judge.TurnCalls);
        Assert.DoesNotContain("còn có trường hợp nào khác cần xử lý không", result.Reply, StringComparison.Ordinal);
        // Thay bằng bước kế tiếp suy TẤT ĐỊNH từ bản đồ — không im lặng, không câu dẫn cụt.
        Assert.Contains("quan hệ cấp trên của các vai trò", result.Reply, StringComparison.Ordinal);
    }

    // MẶT KIA của cùng cái phanh (ca thật cùng dự án, 2026-09-03). Khuôn "<ai đó> sẽ dùng ứng dụng để làm
    // những việc gì? Ví dụ: A, B, hay còn thao tác nào khác?" để CHỦ THỂ ở câu trước và cái đuôi là văn mẫu
    // dùng lại cho mọi vai. BA hỏi xong vai Quản lý trực tiếp rồi hỏi sang vai Nhân viên — một câu hoàn
    // toàn mới — và bị chặn vì trùng đuôi; lượt đó bị thay bằng câu chặn của cổng (xin một ví dụ tính thử)
    // và vai Nhân viên không được hỏi lượt nào. Câu hỏi MỚI của BA phải tới được người dùng.
    [Fact]
    public async Task ANewSubjectAskedWithTheSameSweepShape_ReachesTheUser()
    {
        await SeedAskedManagerRoleQuestionAsync();

        var llm = new FakeLlm(PartialMap)
        {
            ChatReply = new BAChatReply
            {
                Message = "Mình ghi nhận: Quản lý trực tiếp xem danh sách nhân viên và khóa học bắt buộc của "
                    + "họ, xem lịch sử học của họ. Vậy còn vai trò Nhân viên thì sao? Anh/chị cho mình biết: "
                    + "Nhân viên sẽ dùng ứng dụng để làm những việc gì? Ví dụ: xem khóa học bắt buộc của mình, "
                    + "xem lịch sử học, hay còn thao tác nào khác?"
            }
        };

        await using var db = NewDb();
        var result = await NewSut(db, llm).ChatAsync(
            _projectId, "quản lý sẽ xem danh sách nhân viên và khóa học bắt buộc của họ, xem lịch sử học của họ");

        Assert.Contains("Nhân viên sẽ dùng ứng dụng để làm những việc gì", result.Reply, StringComparison.Ordinal);
        Assert.DoesNotContain("quan hệ cấp trên của các vai trò", result.Reply, StringComparison.Ordinal);
    }

    // CHIP BỊ BỎ Ở MỘT LƯỢT CHỌN-NHIỀU KHÔNG CÒN LÀ MỘT CÂU TRẢ LỜI. Từng có một phanh riêng coi nó là
    // câu trả lời "cái này thì không" và chặn mọi câu có/không hỏi lại đúng chip đó; phanh ấy đã được gỡ
    // vì nó chỉ so MẶT CHỮ của chip, không so chủ thể của câu hỏi.
    //
    // Ca thật đã gỡ nó (dự án quản lý khóa học bắt buộc, 2026-09-06): lượt trước bày các chip thuộc tính
    // của KHÓA HỌC — trong đó có "Ngày bắt đầu áp dụng" — và người dùng chỉ tích ba cái. Lượt sau BA hỏi
    // một chủ thể KHÁC: thông tin của chính LẦN GÁN khóa cho vai trò. Phanh thấy "có cần" + "ngày bắt đầu
    // áp dụng" nên chặn, và người dùng nhận về một câu phát lại khô cứng thay cho câu hỏi đúng chỗ của BA.
    [Fact]
    public async Task AYesNoQuestionAboutAChipLeftUnchecked_ReachesTheUser()
    {
        await SeedDeclinedChipTurnAsync();

        var llm = new FakeLlm(PartialMap)
        {
            ChatReply = new BAChatReply
            {
                Message = "Mình ghi nhận mỗi khóa học gồm: tên, mô tả, thời hạn hiệu lực (ví dụ 1 năm). Vậy "
                    + "anh/chị cho mình hỏi: khi gán khóa bắt buộc cho một vai trò, ngoài việc chọn khóa học "
                    + "và vai trò, có cần ghi nhận thêm thông tin gì không, ví dụ như ngày bắt đầu áp dụng?",
                Suggestions = new List<string> { "Có, cần ghi ngày bắt đầu áp dụng", "Không cần thêm thông tin nào khác" }
            }
        };

        await using var db = NewDb();
        var result = await NewSut(db, llm).ChatAsync(
            _projectId, "Tên khóa học, Mô tả khóa học, Thời hạn hiệu lực (ví dụ 1 năm)");

        Assert.Contains("khi gán khóa bắt buộc cho một vai trò", result.Reply, StringComparison.Ordinal);
        Assert.DoesNotContain("quan hệ cấp trên của các vai trò", result.Reply, StringComparison.Ordinal);
    }

    // …và câu MỞ cũng vậy. Lượt hỏi một câu không có mảng `questions`, câu hỏi nằm thẳng ở `message` —
    // đường thứ hai mà transcript phải chở được thì việc bỏ khối prompt mới an toàn.
    [Fact]
    public async Task AnOpenQuestionAskedBefore_ReachesTheModelThroughTheTranscript()
    {
        await SeedAskedOpenQuestionAsync();

        var llm = new FakeLlm(PartialMap) { ChatReply = new BAChatReply { Message = "Nhà máy có bao nhiêu nhân viên?", Suggestions = new List<string> { "Dưới 500" } } };

        await using var db = NewDb();
        await NewSut(db, llm).ChatAsync(_projectId, "khoảng 500");

        Assert.Contains(AskedStory, string.Join("\n", llm.LastChatAssistantMessages), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AGroupTheUserReopenedMayBeAskedAgain()
    {
        await SeedAnsweredBatchAsync();

        // Người dùng vừa nói trong chat "nhóm vai trò chưa đúng" và lượt chắt lọc đã đánh dấu dòng đó ⇒ họ
        // CHỦ ĐỘNG xin được hỏi lại. Phanh phải nhường, nếu không lời đính chính của họ rơi vào im lặng:
        // bản đồ đã hạ nhóm xuống nhưng câu hỏi của BA lại bị lọc mất vì trùng câu cũ.
        var reopenedMap = CoverageMapFixture.DistillReply(
            "- ★ Đối tượng người dùng & vai trò: [MỘT PHẦN] còn thiếu: " + AskedQuestionHistory.ReopenNote + "\n"
            + "- Thông báo / nhắc nhở: [MỘT PHẦN] còn thiếu: khi nào thì gọi");

        var llm = new FakeLlm(reopenedMap)
        {
            ChatReply = new BAChatReply
            {
                Message = "Mình hỏi lại mấy điểm sau nhé:",
                Questions = new List<BAChatQuestion>
                {
                    new() { Group = "Đối tượng người dùng & vai trò", Question = AskedRoles, Suggestions = new List<string> { "Phòng bảo vệ" } },
                    new() { Group = "Thông báo / nhắc nhở", Question = AskedNotify, Suggestions = new List<string> { "Gọi điện" } }
                }
            }
        };

        await using var db = NewDb();
        var result = await NewSut(db, llm).ChatAsync(_projectId, "Nhóm vai trò chưa đúng");

        // Câu của nhóm ĐƯỢC MỞ LẠI sống sót; câu của nhóm còn lại vẫn bị loại vì đã hỏi rồi ⇒ còn một câu
        // ⇒ hạ về đường một-câu.
        Assert.Empty(result.Questions);
        Assert.Equal(AskedRoles, result.Reply);
    }

    [Fact]
    public async Task ANewQuestionOnAPartialGroupIsNotBlocked()
    {
        await SeedAnsweredBatchAsync();

        // Đúng việc BA phải làm với nhóm [MỘT PHẦN]: hỏi phần "còn thiếu:", KHÔNG phát lại câu mở đầu.
        const string followUp = "Anh/chị vừa nói phòng bảo vệ gọi điện nhắc — cuộc gọi đó nổ ra ngay lúc chạm 11 giờ hay tới ca trực mới rà một lượt?";
        var llm = new FakeLlm(PartialMap)
        {
            ChatReply = new BAChatReply { Message = followUp, Suggestions = new List<string> { "Ngay lúc chạm 11 giờ", "Theo ca trực" } }
        };

        await using var db = NewDb();
        var result = await NewSut(db, llm).ChatAsync(_projectId, "Phòng bảo vệ gọi điện nhắc");

        Assert.Equal(followUp, result.Reply);
    }

    // NỬA CÒN LẠI CỦA PHANH: model phải ĐỌC được các câu đã hỏi, không chỉ bị lọc sau khi lỡ hỏi lại.
    //
    // Trước đây việc đó do một khối system message riêng ("## Các câu hỏi BẠN ĐÃ HỎI ở những lượt trước")
    // đảm nhiệm. Khối ấy đã bỏ vì nó dựng từ ĐÚNG danh sách lượt mà transcript gửi nguyên văn ngay sau
    // đó — một bản chép đôi tốn ~5.000 ký tự mỗi lượt, nằm ngoài prefix cache. Hai test dưới đây khoá
    // lại đúng tiền đề của việc bỏ ấy: câu cũ vẫn tới model, qua transcript, và ĐỌC ĐƯỢC.
    [Fact]
    public async Task PreviouslyAskedQuestionsReachTheModelThroughTheTranscript()
    {
        await SeedAnsweredBatchAsync();

        var llm = new FakeLlm(PartialMap) { ChatReply = new BAChatReply { Message = "Nhà máy có bao nhiêu nhân viên?", Suggestions = new List<string> { "Dưới 500" } } };

        await using var db = NewDb();
        await NewSut(db, llm).ChatAsync(_projectId, "Phòng bảo vệ xem dashboard");

        // Lượt GỘP: câu hỏi nằm ở mảng `questions` của lượt BA cũ, không ở `message`.
        var transcript = string.Join("\n", llm.LastChatAssistantMessages);
        Assert.Contains(AskedRoles, transcript, StringComparison.Ordinal);
        Assert.Contains(AskedNotify, transcript, StringComparison.Ordinal);

        // Và KHÔNG còn bản chép thứ hai trong system message — đó là toàn bộ điểm của việc bỏ khối.
        Assert.DoesNotContain(llm.LastChatSystemMessages, m => m.Contains(AskedRoles, StringComparison.Ordinal));
    }

    // Chữ có dấu phải đi lên model NGUYÊN DẠNG. Encoder mặc định của JsonSerializer escape mọi ký tự
    // non-ASCII, nên lượt BA cũ sẽ thành "C\u1EA3m \u01A1n anh/ch\u1ECB…": tốn gấp mấy lần token cho
    // cùng một nội dung, và biến transcript — nay là chỗ DUY NHẤT chở các câu đã hỏi — thành thứ khó
    // đọc đúng lúc phanh chống hỏi lại phụ thuộc vào nó. Hai thay đổi ấy là một cặp, nên khoá lại đây.
    [Fact]
    public async Task TheTranscriptKeepsVietnameseCharactersUnescaped()
    {
        await SeedAnsweredBatchAsync();

        var llm = new FakeLlm(PartialMap) { ChatReply = new BAChatReply { Message = "Nhà máy có bao nhiêu nhân viên?", Suggestions = new List<string> { "Dưới 500" } } };

        await using var db = NewDb();
        await NewSut(db, llm).ChatAsync(_projectId, "Phòng bảo vệ xem dashboard");

        var transcript = string.Join("\n", llm.LastChatAssistantMessages);
        Assert.DoesNotContain("\\u", transcript, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WhenTheCoverageDistillFails_TheTurnReportsTheMapIsStale()
    {
        await SeedAnsweredBatchAsync();

        // Bản đồ đứng im là chuyện người dùng phải thấy: BA vừa dẫn lượt bằng bản đồ CŨ, nên nó có thể
        // hỏi lại đúng nhóm vừa được trả lời — triệu chứng trông hệt "BA không nghe mình nói".
        var llm = new FakeLlm(coverageMap: null) { ChatReply = new BAChatReply { Message = "Nhà máy có bao nhiêu nhân viên?", Suggestions = new List<string> { "Dưới 500" } } };

        await using var db = NewDb();
        var result = await NewSut(db, llm).ChatAsync(_projectId, "Phòng bảo vệ xem dashboard");

        Assert.True(result.CoverageStale);
        Assert.Equal(2, llm.CoverageCalls); // đã thử lại một lần trước khi chịu thua
    }

    // ==== CHIP RỖNG — do trọng tài phán, chốt chặn thi hành ====
    // "Khác", "Quy tắc khác", "Other": chip không chở câu trả lời nào, bấm là gửi đi một lượt rỗng. Trước
    // đây BAChatReplyParser tự dò bằng sáu bảng cụm tiếng Việt; nay InterviewJudge phán, và code chỉ giữ
    // hai chốt HÌNH DẠNG: xoá đúng chip khớp nguyên văn, và xoá xong phải còn ≥ 2 chip.
    [Fact]
    public async Task AnEmptyChipTheJudgeNames_IsDropped_FromASingleQuestionTurn()
    {
        var llm = new FakeLlm(PartialMap)
        {
            ChatReply = new BAChatReply
            {
                Message = "Which state does the record stay in if one party has not signed?",
                Suggestions = new List<string> { "Pending signature", "Draft", "Other" }
            }
        };
        var judge = new StubInterviewJudge
        {
            Turn = new TurnJudgeVerdict { EmptyChips = { new TurnJudgeChips { Question = 1, Chips = { "Other" } } } }
        };

        await using var db = NewDb();
        var result = await NewSut(db, llm, judge).ChatAsync(_projectId, "We need a signing workflow");

        Assert.Equal(new[] { "Pending signature", "Draft", "Other" }, judge.LastTurnQuestions.Single().Chips);
        Assert.Equal(new[] { "Pending signature", "Draft" }, result.Suggestions);
    }

    // Bộ HAI chip xin chốt: vế "khác" là một trong hai nhánh trả lời — xoá nó là biến câu hỏi thành cái gật
    // bắt buộc. Và một chip trọng tài BỊA ra (không khớp chip nào đang có) không xoá được gì.
    [Fact]
    public async Task TheEmptyChipVerdict_NeverLeavesFewerThanTwoChips_NorDropsAChipItDidNotSee()
    {
        var llm = new FakeLlm(PartialMap)
        {
            ChatReply = new BAChatReply
            {
                Message = "Mình hiểu là mỗi JD chỉ gán cho một vị trí, đúng không ạ?",
                Suggestions = new List<string> { "Đồng ý", "Tôi muốn khác" }
            }
        };
        var judge = new StubInterviewJudge
        {
            Turn = new TurnJudgeVerdict
            {
                EmptyChips = { new TurnJudgeChips { Question = 1, Chips = { "Tôi muốn khác", "Chip không tồn tại" } } }
            }
        };

        await using var db = NewDb();
        var result = await NewSut(db, llm, judge).ChatAsync(_projectId, "JD gán theo vị trí");

        Assert.Equal(new[] { "Đồng ý", "Tôi muốn khác" }, result.Suggestions);
    }

    // ==== CHIP BẤT ĐỒNG — do trọng tài phán, giao diện đọc nhãn ====
    // Vế "khác" của bộ chip xin chốt: bấm vào thì UI mở ô nhập tại chỗ thay vì gửi ngay một câu bác trần.
    // Trước đây requirements.js dò bằng một bảng cụm tiếng Việt (DISSENT_CHIP_CUES); nay trọng tài phán theo
    // nghĩa, code giữ chốt HÌNH DẠNG: chỉ nhãn chip đang có trên hàng (khớp theo khoá, không phân biệt hoa
    // thường), và nhãn được LƯU để F5 vẫn render đúng.
    [Fact]
    public async Task ADissentChipTheJudgeNames_IsFlagged_AndSavedWithTheTurn()
    {
        var llm = new FakeLlm(PartialMap)
        {
            ChatReply = new BAChatReply
            {
                Message = "I understand each JD maps to exactly one position, right?",
                Suggestions = new List<string> { "Agreed", "No, it works differently" }
            }
        };
        var judge = new StubInterviewJudge
        {
            Turn = new TurnJudgeVerdict
            {
                DissentChips = { new TurnJudgeChips { Question = 1, Chips = { "no, it works differently", "A chip that does not exist" } } }
            }
        };

        await using var db = NewDb();
        var result = await NewSut(db, llm, judge).ChatAsync(_projectId, "JDs are per position");

        Assert.Equal(new[] { "No, it works differently" }, result.DissentSuggestions);
        var saved = db.AgentConversations.AsNoTracking()
            .Where(c => c.ProjectId == _projectId && c.Role == "assistant")
            .OrderBy(c => c.CreatedAt).ToList().Last();
        Assert.Equal(new[] { "No, it works differently" }, JsonSerializer.Deserialize<List<string>>(saved.DissentSuggestions!));
    }

    // Trọng tài vắng ⇒ không nhãn ⇒ bấm là gửi ngay (đúng hành vi trước khi có ô nhập tại chỗ). Thẻ hỏi gộp
    // không đọc nhãn này: mỗi câu trên thẻ đã có sẵn ô "Ý khác" luôn mở.
    [Fact]
    public async Task WithoutAVerdict_OrOnABatchTurn_NoChipIsFlaggedAsDissent()
    {
        var single = new FakeLlm(PartialMap)
        {
            ChatReply = new BAChatReply
            {
                Message = "Mình hiểu là mỗi JD chỉ gán cho một vị trí, đúng không ạ?",
                Suggestions = new List<string> { "Đồng ý", "Tôi muốn khác" }
            }
        };
        await using (var db = NewDb())
        {
            var result = await NewSut(db, single, new StubInterviewJudge()).ChatAsync(_projectId, "JD gán theo vị trí");
            Assert.Empty(result.DissentSuggestions);
            var saved = db.AgentConversations.AsNoTracking()
                .Where(c => c.ProjectId == _projectId && c.Role == "assistant")
                .OrderBy(c => c.CreatedAt).ToList().Last();
            Assert.Null(saved.DissentSuggestions);
        }

        var batch = new FakeLlm(PartialMap)
        {
            ChatReply = new BAChatReply
            {
                Message = "Mình hỏi 2 điểm:",
                Questions = new List<BAChatQuestion>
                {
                    new() { Group = "Quy mô sử dụng", Question = "Áng chừng bao nhiêu nhân viên?", Suggestions = new List<string> { "Dưới 500", "Trên 500" } },
                    new() { Group = "Quy tắc nghiệp vụ", Question = "Mình hiểu là làm tròn lên, đúng không?", Suggestions = new List<string> { "Đồng ý", "Tôi muốn khác" } }
                }
            }
        };
        var judge = new StubInterviewJudge
        {
            Turn = new TurnJudgeVerdict { DissentChips = { new TurnJudgeChips { Question = 1, Chips = { "Trên 500" } } } }
        };
        await using (var db = NewDb())
        {
            var result = await NewSut(db, batch, judge).ChatAsync(_projectId, "Cần app theo dõi giờ làm");
            Assert.Empty(result.DissentSuggestions);
        }
    }

    [Fact]
    public async Task AnEmptyChip_IsDroppedFromTheRightRowOfABatchTurn()
    {
        var llm = new FakeLlm(PartialMap)
        {
            ChatReply = new BAChatReply
            {
                Message = "Mình hỏi 2 điểm:",
                Questions = new List<BAChatQuestion>
                {
                    new() { Group = "Quy mô sử dụng", Question = "Áng chừng bao nhiêu nhân viên?", Suggestions = new List<string> { "Dưới 500", "Trên 500", "Khác" } },
                    new() { Group = "Vòng đời & trạng thái", Question = "Hồ sơ có những trạng thái nào?", Suggestions = new List<string> { "Mới", "Đã xử lý", "Trạng thái khác" } }
                }
            }
        };
        var judge = new StubInterviewJudge
        {
            Turn = new TurnJudgeVerdict { EmptyChips = { new TurnJudgeChips { Question = 2, Chips = { "Trạng thái khác" } } } }
        };

        await using var db = NewDb();
        var result = await NewSut(db, llm, judge).ChatAsync(_projectId, "Cần app theo dõi giờ làm");

        Assert.Equal(new[] { "Dưới 500", "Trên 500", "Khác" }, result.Questions[0].Suggestions);
        Assert.Equal(new[] { "Mới", "Đã xử lý" }, result.Questions[1].Suggestions);
    }

    // ==== CẶP CHIP CÓ / KHÔNG — do trọng tài phán, chốt chặn thi hành ====
    // Hỏi báo cáo hay ngoại lệ bằng ["No", "Yes, let me explain"] là đóng cả nhóm bằng một cú bấm. Trước đây
    // InterviewQuestionRules dò "một chip mở đầu bằng «không», một chip mở đầu bằng «có»" — câm với mọi ngôn
    // ngữ khác. Nay InterviewJudge phán, code giữ phần hình dạng (đúng hai chip, đúng hai nhóm bị cấm).
    [Fact]
    public async Task AYesNoPairTheJudgeNames_IsOpened_InTheReportGroup()
    {
        var llm = new FakeLlm(PartialMap)
        {
            ChatReply = new BAChatReply
            {
                Message = "Two quick points:",
                Questions = new List<BAChatQuestion>
                {
                    new() { Group = "Báo cáo / thống kê", Question = "Do you need any report from the app?", Suggestions = new List<string> { "No", "Yes, let me explain" } },
                    new() { Group = "Quy mô sử dụng", Question = "Roughly how many people will use it?", Suggestions = new List<string> { "Under 500", "Over 500" } }
                }
            }
        };
        var judge = new StubInterviewJudge { Turn = new TurnJudgeVerdict { YesNoChips = { 1, 2 } } };

        await using var db = NewDb();
        var result = await NewSut(db, llm, judge).ChatAsync(_projectId, "We need a time tracking app");

        // Câu báo cáo thành câu MỞ; câu quy mô không thuộc nhóm bị cấm nên giữ nguyên dù trọng tài có nêu.
        Assert.Equal(2, result.Questions.Count);
        Assert.Empty(result.Questions[0].Suggestions);
        Assert.True(result.Questions[0].OpenEnded);
        Assert.Equal(new[] { "Under 500", "Over 500" }, result.Questions[1].Suggestions);
    }

    // Câu NGOẠI LỆ vừa bị mở thì thành câu đào — nó phải đứng một mình trong lượt, đúng như khi model tự
    // khai `openEnded`. Luật hỏi-một-mình chạy lại SAU phanh chống hỏi lại, vì phanh đọc phán quyết theo số
    // thứ tự câu.
    [Fact]
    public async Task AnExceptionQuestionOpenedByTheVerdict_TakesOverTheWholeTurn()
    {
        var llm = new FakeLlm(PartialMap)
        {
            ChatReply = new BAChatReply
            {
                Message = "Two quick points:",
                Questions = new List<BAChatQuestion>
                {
                    new() { Group = "Quy mô sử dụng", Question = "Roughly how many people will use it?", Suggestions = new List<string> { "Under 500", "Over 500" } },
                    new() { Group = "Luồng ngoại lệ & trường hợp đặc biệt", Question = "Is there any special case when assigning a locker?", Suggestions = new List<string> { "No", "Yes, let me explain" } }
                }
            }
        };
        var judge = new StubInterviewJudge { Turn = new TurnJudgeVerdict { YesNoChips = { 2 } } };

        await using var db = NewDb();
        var result = await NewSut(db, llm, judge).ChatAsync(_projectId, "We need a locker app");

        Assert.Empty(result.Questions);
        Assert.Contains("Is there any special case when assigning a locker?", result.Reply);
        Assert.DoesNotContain("how many people", result.Reply);
        Assert.Empty(result.Suggestions);
    }

    // ==== KHÔNG PHỤ THUỘC NGÔN NGỮ ====
    // Ca đã đẻ ra lượt trọng tài: phanh cũ cắt lấy "vế hỏi" rồi so, và chỉ nhận ra câu XIN GẬT qua một bảng
    // cụm tiếng Việt. Ở một buổi tiếng Anh, hai lượt xin xác nhận hai nội dung KHÁC nhau cùng kết bằng "Is my
    // understanding correct?" có vế hỏi trùng khít ⇒ lượt sau bị coi là hỏi lại và bị thay bằng câu chặn.
    // Nay lưới tất định chỉ bắt câu trùng NGUYÊN VĂN cả lượt, nên lượt này tới được người dùng.
    [Fact]
    public async Task TwoEnglishConfirmationsOfDifferentContent_AreNotMistakenForARepeat()
    {
        await using (var seed = NewDb())
        {
            seed.AgentConversations.Add(new AgentConversation
            {
                ProjectId = _projectId, AgentId = _baId, Role = "assistant",
                Message = "So a job description is created by HR and approved by the head of department. Is my understanding correct?",
                Suggestions = JsonSerializer.Serialize(new[] { "Yes", "No, let me correct it" }),
                CreatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            });
            seed.AgentConversations.Add(new AgentConversation
            {
                ProjectId = _projectId, AgentId = _baId, Role = "user", Message = "Yes",
                CreatedAt = new DateTime(2026, 1, 1, 0, 0, 1, DateTimeKind.Utc)
            });
            await seed.SaveChangesAsync();
        }

        const string second = "So an approved job description can only change through a new version. Is my understanding correct?";
        var llm = new FakeLlm(PartialMap)
        {
            ChatReply = new BAChatReply { Message = second, Suggestions = new List<string> { "Yes", "No, let me correct it" } }
        };

        await using var db = NewDb();
        // Trọng tài (ở đây: không phán gì) được hỏi, và không ai khác tự ý chặn lượt.
        var result = await NewSut(db, llm, new StubInterviewJudge()).ChatAsync(_projectId, "Changes need a new version");

        Assert.Equal(second, result.Reply);
    }

    // Chưa hỏi câu nào thì không có gì để hỏi lại: một con số trọng tài bịa ra không được xoá câu hỏi ĐẦU
    // TIÊN của buổi phỏng vấn.
    [Fact]
    public async Task ARepeatVerdict_IsIgnored_WhenNothingHasBeenAskedYet()
    {
        const string first = "Ứng dụng này cần giải quyết bài toán gì?";
        var llm = new FakeLlm(PartialMap) { ChatReply = new BAChatReply { Message = first, OpenEnded = true } };
        var judge = new StubInterviewJudge { Turn = new TurnJudgeVerdict { RepeatsJudged = true, Repeats = { 1 } } };

        await using var db = NewDb();
        var result = await NewSut(db, llm, judge).ChatAsync(_projectId, "Cần app theo dõi giờ làm");

        Assert.Equal(first, result.Reply);
    }

    // "HỎI LẠI" LÀ XIN LẠI THÔNG TIN ĐÃ CÓ, không phải đặt lại một câu đã từng đặt. Người dùng lờ câu kể
    // quy trình đi (đáp một chuyện khác), BA hỏi lại đúng câu đó, NGUYÊN VĂN. Trọng tài — thứ đọc được câu
    // đáp — nói đây không phải hỏi lại; lưới khớp nguyên văn không được tự ý chặn chồng lên phán quyết ấy,
    // vì nó chỉ biết câu đã được ĐẶT, không biết câu đã được TRẢ LỜI.
    [Fact]
    public async Task AQuestionTheUserSkipped_ReachesTheUserAgain_WhenTheJudgeSaysItIsNotARepeat()
    {
        await SeedSkippedOpenQuestionAsync();

        var llm = new FakeLlm(PartialMap)
        {
            ChatReply = new BAChatReply { Message = AskedStory, OpenEnded = true }
        };
        var judge = new StubInterviewJudge { Turn = new TurnJudgeVerdict { RepeatsJudged = true } };

        await using var db = NewDb();
        var result = await NewSut(db, llm, judge).ChatAsync(_projectId, "Có, quản lý cần xem trên điện thoại");

        Assert.Equal(AskedStory, result.Reply);
        // Trọng tài nhìn thấy câu hỏi CÙNG câu người dùng đã đáp sau nó — nguyên liệu để biết câu đó chưa
        // được trả lời.
        var asked = judge.LastAskedTurns.Last();
        Assert.Equal(new[] { AskedStory }, asked.Questions);
        Assert.Contains(asked.Replies, r => r.Contains("điện thoại", StringComparison.Ordinal));
    }

    // Trọng tài VẮNG (lỗi, hoặc không cấu hình) thì lưới khớp nguyên văn là đường lùi và vẫn chặn — chiều ít
    // hại hơn khi không ai đọc được câu đáp. Cùng hội thoại với test ngay trên.
    [Fact]
    public async Task WithoutAJudgeVerdict_AVerbatimReplayIsStillBlocked()
    {
        await SeedSkippedOpenQuestionAsync();

        var llm = new FakeLlm(PartialMap)
        {
            ChatReply = new BAChatReply { Message = AskedStory, OpenEnded = true }
        };
        // Phán quyết rỗng KHÔNG mang cờ RepeatsJudged: đúng hình dạng TurnJudgeVerdict.Merge trả về khi
        // lời gọi repeats hỏng.
        var judge = new StubInterviewJudge { Turn = new TurnJudgeVerdict() };

        await using var db = NewDb();
        var result = await NewSut(db, llm, judge).ChatAsync(_projectId, "Có, quản lý cần xem trên điện thoại");

        Assert.NotEqual(AskedStory, result.Reply);
    }

    // Hội thoại nền của mọi test: BA hỏi GỘP hai câu, người dùng trả lời cả hai trong một lượt (đúng
    // định dạng "- câu hỏi: trả lời" mà thẻ hỏi gộp sinh ra).
    private async Task SeedAnsweredBatchAsync()
    {
        await using var db = NewDb();
        var baseTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        db.AgentConversations.Add(new AgentConversation
        {
            ProjectId = _projectId,
            AgentId = _baId,
            Role = "user",
            Message = "Cần app hiển thị nhân viên làm quá 11 giờ trong nhà máy",
            CreatedAt = baseTime
        });
        db.AgentConversations.Add(new AgentConversation
        {
            ProjectId = _projectId,
            AgentId = _baId,
            Role = "assistant",
            Message = "Cảm ơn. Mình hỏi 2 điểm sau nhé:",
            Questions = JsonSerializer.Serialize(new[]
            {
                new BAChatQuestion { Group = "Đối tượng người dùng & vai trò", Question = AskedRoles, Suggestions = new List<string> { "Phòng bảo vệ" } },
                new BAChatQuestion { Group = "Thông báo / nhắc nhở", Question = AskedNotify, Suggestions = new List<string> { "Gọi điện" } }
            }),
            CreatedAt = baseTime.AddSeconds(1)
        });
        db.AgentConversations.Add(new AgentConversation
        {
            ProjectId = _projectId,
            AgentId = _baId,
            Role = "user",
            Message = $"- {AskedRoles}: Phòng bảo vệ xem dashboard, phòng nhân sự xem history\n"
                      + $"- {AskedNotify}: Gọi điện cho nhân viên, không được thì gọi manager",
            CreatedAt = baseTime.AddSeconds(2)
        });
        await db.SaveChangesAsync();
    }

    // Hội thoại nền cho ca ĐỔI CHỦ THỂ: BA vừa hỏi xong vai Quản lý trực tiếp bằng khuôn câu có đuôi vét,
    // và người dùng đã trả lời.
    // Hội thoại nền cho ca chip bị bỏ: một lượt CHỌN-NHIỀU bày năm thuộc tính của khóa học, người dùng
    // chỉ tích ba — "Ngày bắt đầu áp dụng" và "Đối tượng áp dụng" ở lại ngoài câu trả lời.
    private async Task SeedDeclinedChipTurnAsync()
    {
        await using var db = NewDb();
        var baseTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        db.AgentConversations.Add(new AgentConversation
        {
            ProjectId = _projectId,
            AgentId = _baId,
            Role = "assistant",
            Message = "Cảm ơn anh/chị. Vậy anh/chị cho mình hỏi: mỗi khóa học cần quản lý những thông tin "
                + "nào? Ví dụ như tên khóa, thời hạn hiệu lực, ngày bắt đầu áp dụng...",
            Suggestions = JsonSerializer.Serialize(new[]
            {
                "Tên khóa học", "Mô tả khóa học", "Thời hạn hiệu lực (ví dụ 1 năm)",
                "Ngày bắt đầu áp dụng", "Đối tượng áp dụng (theo vai trò)"
            }),
            SuggestionsMultiSelect = true,
            CreatedAt = baseTime
        });
        db.AgentConversations.Add(new AgentConversation
        {
            ProjectId = _projectId,
            AgentId = _baId,
            Role = "user",
            Message = "Tên khóa học, Mô tả khóa học, Thời hạn hiệu lực (ví dụ 1 năm)",
            CreatedAt = baseTime.AddSeconds(1)
        });
        await db.SaveChangesAsync();
    }

    private async Task SeedAskedManagerRoleQuestionAsync()
    {
        await using var db = NewDb();
        var baseTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        db.AgentConversations.Add(new AgentConversation
        {
            ProjectId = _projectId,
            AgentId = _baId,
            Role = "assistant",
            Message = "Cảm ơn anh/chị. Mình ghi nhận: Admin được người quản trị hệ thống chỉ định sẵn. Bây giờ "
                + "mình muốn làm rõ thêm về vai trò của Quản lý trực tiếp trong ứng dụng. Anh/chị cho mình "
                + "biết: Quản lý trực tiếp sẽ dùng ứng dụng để làm những việc gì? Ví dụ: xem danh sách nhân "
                + "viên và khóa học bắt buộc của họ, hay còn thao tác nào khác?",
            CreatedAt = baseTime
        });
        db.AgentConversations.Add(new AgentConversation
        {
            ProjectId = _projectId,
            AgentId = _baId,
            Role = "user",
            Message = "quản lý sẽ xem danh sách nhân viên và khóa học bắt buộc của họ, xem lịch sử học của họ",
            CreatedAt = baseTime.AddSeconds(1)
        });
        await db.SaveChangesAsync();
    }

    // Hội thoại nền cho ca câu HỎI-VÉT: BA hỏi vét các trường hợp đặc biệt — KHÔNG chip, đúng như lượt
    // thật — và người dùng chỉ trả lời được hai trong ba ca mà chính BA nêu ví dụ.
    private async Task SeedAskedSweepQuestionAsync()
    {
        await using var db = NewDb();
        var baseTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        db.AgentConversations.Add(new AgentConversation
        {
            ProjectId = _projectId,
            AgentId = _baId,
            Role = "assistant",
            Message = "Mình đã ghi nhận: tất cả nhân viên trong nhà máy sẽ dùng ứng dụng này. Vậy mình còn một "
                + "điểm cần làm rõ về các trường hợp đặc biệt: ngoài việc khóa học hết hạn, còn có trường hợp "
                + "nào khác cần xử lý không? Ví dụ như nhân viên nghỉ việc, chuyển phòng ban, hay khóa học bị hủy...",
            CreatedAt = baseTime
        });
        db.AgentConversations.Add(new AgentConversation
        {
            ProjectId = _projectId,
            AgentId = _baId,
            Role = "user",
            Message = "nhân viên nghỉ việc thì khóa học bắt buộc chuyển thành \"Đóng\", nhân viên chuyển vai "
                + "trò thì gán khóa mới theo vai trò mới",
            CreatedAt = baseTime.AddSeconds(1)
        });
        await db.SaveChangesAsync();
    }

    // Hội thoại nền cho hai test câu MỞ: BA xin một lời kể (không chip), người dùng kể xong.
    // Lượt BA đúng khuôn prompt bắt: một đoạn PHÁT LẠI rồi mới tới câu hỏi.
    private async Task SeedAskedWithRecapAsync()
    {
        await using var db = NewDb();
        var baseTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        db.AgentConversations.Add(new AgentConversation
        {
            ProjectId = _projectId,
            AgentId = _baId,
            Role = "assistant",
            Message = "Cảm ơn anh/chị! Mình đã ghi nhận: Manager tự quản lý JD của orgUnit mình. Vậy khi JD đã "
                + "available và được gán cho nhân viên, nếu cần chỉnh sửa hoặc ngừng sử dụng JD đó thì xử lý "
                + "như thế nào?",
            Suggestions = "[\"Chỉ được sửa khi chưa gán cho ai\"]",
            CreatedAt = baseTime
        });
        db.AgentConversations.Add(new AgentConversation
        {
            ProjectId = _projectId,
            AgentId = _baId,
            Role = "user",
            Message = "Ngừng sử dụng thì không gán mới nữa nhưng vẫn giữ lịch sử",
            CreatedAt = baseTime.AddSeconds(1)
        });
        await db.SaveChangesAsync();
    }

    // BA xin kể quy trình, người dùng lờ câu đó đi và hỏi ngược một chuyện khác — câu kể chưa được trả lời.
    private async Task SeedSkippedOpenQuestionAsync()
    {
        await using var db = NewDb();
        var baseTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        db.AgentConversations.Add(new AgentConversation
        {
            ProjectId = _projectId, AgentId = _baId, Role = "assistant", Message = AskedStory, CreatedAt = baseTime
        });
        db.AgentConversations.Add(new AgentConversation
        {
            ProjectId = _projectId, AgentId = _baId, Role = "user",
            Message = "app này có cần chạy trên điện thoại không?", CreatedAt = baseTime.AddSeconds(1)
        });
        db.AgentConversations.Add(new AgentConversation
        {
            ProjectId = _projectId, AgentId = _baId, Role = "assistant",
            Message = "Mình ghi nhận nhu cầu dùng trên điện thoại.", CreatedAt = baseTime.AddSeconds(2)
        });
        await db.SaveChangesAsync();
    }

    private async Task SeedAskedOpenQuestionAsync()
    {
        await using var db = NewDb();
        var baseTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        db.AgentConversations.Add(new AgentConversation
        {
            ProjectId = _projectId,
            AgentId = _baId,
            Role = "assistant",
            Message = AskedStory,
            CreatedAt = baseTime
        });
        db.AgentConversations.Add(new AgentConversation
        {
            ProjectId = _projectId,
            AgentId = _baId,
            Role = "user",
            Message = "hiện tại việc tạo và gán JD được HRBP làm trong 2 file excel, HRBP tự thêm sửa xóa",
            CreatedAt = baseTime.AddSeconds(1)
        });
        await db.SaveChangesAsync();
    }

    private async Task<AgentConversation> LastAssistantTurnAsync()
    {
        await using var db = NewDb();
        return await db.AgentConversations
            .Where(c => c.ProjectId == _projectId && c.Role == "assistant")
            .OrderByDescending(c => c.CreatedAt).ThenByDescending(c => c.Id)
            .FirstAsync();
    }

    // Cùng harness dựng BAChatService như BAChatRetryTests (không scope factory ⇒ các bước chuẩn bị chạy
    // tuần tự trên chính db của test).
    private static BAChatService NewSut(AppDbContext db, ILlmClient llm, InterviewJudge? judge = null)
    {
        var config = new ConfigurationBuilder().Build();
        var prompts = new StubPrompts();
        return new BAChatService(
            db,
            llm,
            prompts,
            new SourceContextBuilder(config, NullLogger<SourceContextBuilder>.Instance),
            new BAChatReplyParser(),
            new ConversationMemoryService(db, llm, prompts),
            new UserMemoryService(db, llm, prompts),
            new RequirementCoverageService(db, llm, prompts, new CoverageChecklist(prompts)),
            new OrganizationContextService(db, prompts,
                new OrgChartProvider(db, new MemoryCache(new MemoryCacheOptions())),
                new MemoryCache(new MemoryCacheOptions()), NullLogger<OrganizationContextService>.Instance),
            new BAAgentResolver(db),
            new BAConversationLog(db),
            new ReportMapDraftService(db, llm, prompts),
            new ChecklistNoteStore(db, TestOrgChart.NewProvider(db)),
            scopeFactory: null,
            turnTracker: null,
            judge: judge);
    }

    private AppDbContext NewDb() => new(_options, new PassthroughApiKeyProtector());

    public void Dispose() => _connection.Dispose();

    // coverageMap = null ⇒ lượt chắt lọc bản đồ LỖI (fail-open). Mọi lời gọi text khác (bộ nhớ, hồ sơ
    // user, decision log) cũng fail-open nên không cần dựng riêng.
    private sealed class FakeLlm : ILlmClient
    {
        private readonly string? _coverageMap;

        public FakeLlm(string? coverageMap) => _coverageMap = coverageMap;

        public BAChatReply ChatReply = new() { Message = "Đã ghi nhận." };
        public int CoverageCalls;
        public List<string> LastChatSystemMessages = new();
        public List<string> LastChatAssistantMessages = new();

        public Task<LlmCallResult> ChatWithLogAsync(AiModel model, List<ChatMessage> messages, ModelCallLogContext logContext, Action<string>? onToken = null, CancellationToken cancellationToken = default)
        {
            if (logContext.Purpose != "BARequirementCoverage")
                return Task.FromResult(new LlmCallResult { IsSuccess = false, ErrorMessage = "not used in this test" });

            CoverageCalls++;
            return Task.FromResult(_coverageMap == null
                ? new LlmCallResult { IsSuccess = false, ErrorMessage = "distill lỗi" }
                : new LlmCallResult { IsSuccess = true, Content = _coverageMap });
        }

        public Task<(LlmCallResult Result, T? Value)> ChatStructuredAsync<T>(AiModel model, List<ChatMessage> messages, ModelCallLogContext logContext, Action<string>? onToken = null, CancellationToken cancellationToken = default) where T : class
        {

            // Bản đồ bao phủ nay đi qua đường structured output (RequirementCoverageService). Fake trả về
            // Value null để service rơi xuống nhánh parse văn xuôi — đúng nhánh mà một model không nhận
            // response_format sẽ chạy — nên các test ở đây vẫn seed bản đồ bằng text như trước.
            if (logContext.Purpose == "BARequirementCoverage")
                return Task.FromResult((ChatWithLogAsync(model, messages, logContext, onToken, cancellationToken).Result, (T?)null));
            if (logContext.Purpose != "BAChat")
                throw new InvalidOperationException($"Unexpected structured call: {logContext.Purpose}");

            LastChatSystemMessages = messages
                .Where(m => m.Role == ChatRole.System)
                .Select(m => m.Text ?? string.Empty)
                .ToList();

            // Các lượt BA cũ trong transcript. Từ khi khối "## Các câu hỏi BẠN ĐÃ HỎI…" bị bỏ, ĐÂY là
            // chỗ duy nhất model đọc lại được các câu nó đã hỏi, nên test phải soi đúng chỗ này.
            LastChatAssistantMessages = messages
                .Where(m => m.Role == ChatRole.Assistant)
                .Select(m => m.Text ?? string.Empty)
                .ToList();

            return Task.FromResult((new LlmCallResult { IsSuccess = true, Content = "{}" }, (T?)(object)ChatReply));
        }
    }

    private sealed class StubPrompts : PromptTemplateService
    {
        public StubPrompts() : base(null!) { }
        public override string Get(string relativePath) => "## prompt stub";
    }
}
