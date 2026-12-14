using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Requirements;
using Xunit;
using ICOGenerator.Services.Requirements.Coverage;

namespace ICOGenerator.Tests.Requirements;

// Phép ráp bản vá của lượt distill lên trạng thái đang lưu. Phần cắm vào đường ghi nằm ở
// RequirementCoverageServiceTests; ở đây là ranh giới của chính phép ráp — nhất là việc nó vẫn đọc đúng một
// ẢNH CHỤP đầy đủ (prompt cũ còn ghi đè ở Prompt Studio, hoặc model lỡ chép lại hết).
public class CoveragePatchTests
{
    private static readonly IReadOnlyList<OpenQuestionEntry> Existing = new[]
    {
        new OpenQuestionEntry { Group = "Vòng đời & trạng thái", Text = "ở ứng dụng mới, giấy phép đi qua những trạng thái nào" },
        new OpenQuestionEntry
        {
            Group = "Quy trình hiện tại & điểm khó", Text = "hiện nay, giấy phép được duyệt qua mấy bước",
            Status = OpenQuestionEntry.Answered, Answer = "an toàn ký rồi trưởng ca ký"
        }
    };

    // Model chép lại cả danh sách (không kèm id) như thời ảnh chụp ⇒ không đẻ ra bản trùng: câu chữ khớp
    // một câu đang có thì đó là câu ấy, dù khác hoa/thường hay khoảng trắng.
    [Fact]
    public void AFullSnapshotWithoutIds_DoesNotDuplicateTheExistingQuestions()
    {
        var merged = CoveragePatch.MergeQuestions(Existing, new[]
        {
            new CoverageQuestionChange { Group = "Vòng đời & trạng thái", Text = "Ở ứng dụng mới,  giấy phép đi qua những trạng thái nào" },
            new CoverageQuestionChange
            {
                Group = "Quy trình hiện tại & điểm khó", Text = "hiện nay, giấy phép được duyệt qua mấy bước",
                Status = OpenQuestionEntry.Answered, Answer = "an toàn ký rồi trưởng ca ký"
            }
        }, dropped: null);

        Assert.Equal(2, merged.Count);
        Assert.True(merged[0].IsOpen);
        Assert.False(merged[1].IsOpen);
    }

    // Mở lại một câu đã đóng ⇒ câu trả lời cũ bị xoá: một mục MỞ mang câu trả lời là một mục tự mâu thuẫn.
    [Fact]
    public void ReopeningAnAnsweredQuestion_ClearsItsAnswer()
    {
        var merged = CoveragePatch.MergeQuestions(Existing,
            new[] { new CoverageQuestionChange { Id = 2, Status = OpenQuestionEntry.Open } }, dropped: null);

        Assert.True(merged[1].IsOpen);
        Assert.Equal(string.Empty, merged[1].Answer);
        Assert.Equal("hiện nay, giấy phép được duyệt qua mấy bước", merged[1].Text);
    }

    // Đóng một câu mà không kèm câu trả lời mới ⇒ giữ câu trả lời đang có thay vì xoá trắng nó.
    [Fact]
    public void ClosingWithoutANewAnswer_KeepsTheRecordedOne()
    {
        var merged = CoveragePatch.MergeQuestions(Existing,
            new[] { new CoverageQuestionChange { Id = 2, Status = OpenQuestionEntry.Answered } }, dropped: null);

        Assert.Equal("an toàn ký rồi trưởng ca ký", merged[1].Answer);
    }

    // Số thứ tự là số của khối ECHO, không phải của danh sách đang lớn dần: một câu mới nối vào trước không
    // làm lệch mục #2.
    [Fact]
    public void Ids_PointIntoTheEchoedList_EvenAfterNewQuestionsAreAdded()
    {
        var merged = CoveragePatch.MergeQuestions(Existing, new[]
        {
            new CoverageQuestionChange { Text = "ở ứng dụng mới, ai duyệt giấy phép làm việc trên cao" },
            new CoverageQuestionChange { Id = 2, Text = "hiện nay, giấy phép được duyệt qua những ai", Status = OpenQuestionEntry.Answered }
        }, dropped: new[] { 1 });

        Assert.Equal(
            new[] { "hiện nay, giấy phép được duyệt qua những ai", "ở ứng dụng mới, ai duyệt giấy phép làm việc trên cao" },
            merged.Select(q => q.Text));
    }

    // Không làm bẩn danh sách nguồn — đường ghi còn đọc nó cho IsCarriedOver.
    [Fact]
    public void MergeQuestions_DoesNotMutateTheExistingList()
    {
        CoveragePatch.MergeQuestions(Existing,
            new[] { new CoverageQuestionChange { Id = 1, Status = OpenQuestionEntry.Answered, Answer = "x" } }, dropped: new[] { 2 });

        Assert.True(Existing[0].IsOpen);
        Assert.Equal(string.Empty, Existing[0].Answer);
    }

    // Dòng khớp theo KHOÁ; model bỏ sót khoá thì khớp theo nhãn (kể cả nhãn viết gọn) — chứ không nối thêm
    // một dòng trùng nhóm.
    [Theory]
    [InlineData("exceptions", "Luồng ngoại lệ & trường hợp đặc biệt")]
    [InlineData("", "Luồng ngoại lệ")]
    public void APatchedRow_MatchesByKey_OrByLabel(string key, string label)
    {
        var existing = new[]
        {
            new CoverageMapItem { Label = "Mục tiêu / bài toán", Status = CoverageStatus.Clear, Known = new[] { "app PTW" } },
            new CoverageMapItem { Label = "Luồng ngoại lệ & trường hợp đặc biệt", Status = CoverageStatus.NotAsked }
        };
        var changed = new[]
        {
            new CoverageMapItem { Key = key, Label = label, Status = CoverageStatus.Partial, Known = new[] { "giấy phép quá hạn thì khoá" } }
        };

        var merged = CoveragePatch.MergeItems(existing, changed);

        Assert.Equal(2, merged.Count);
        Assert.Equal(CoverageStatus.Partial, merged[1].Status);
        Assert.Equal(CoverageStatus.NotAsked, existing[1].Status);
    }
}
