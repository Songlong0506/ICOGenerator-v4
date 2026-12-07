using Xunit;

namespace ICOGenerator.Tests.Requirements;

// Hai luật phỏng vấn sinh ra từ một lần chạy e2e đóng vai trưởng phòng mới về, không rành quy trình, giao
// hẳn cho BA tự define (dự án claim/8D):
//
// 1. Người dùng GIAO QUYỀN mà BA vẫn mở mỗi chủ đề bằng "hiện nay team làm những bước nào?" (3 lần), đề xuất
//    từng điểm một (mỗi điểm một lượt) và không đem thông lệ ngành vào dù được bảo "best practice thì em
//    cứ quyết" — buổi phỏng vấn ~25 lượt, gần nửa chi phí của cả hành trình.
// 2. Ghi chú sửa Brief ghi rõ "không cần hỏi lại anh" mà vòng soạn vẫn DỪNG vì BA hỏi lại hai điều suy ra
//    được ("mọi người có cùng ở nhà máy HCM không?") — người dùng tưởng bản mới đang được soạn.
//
// Không máy nào suy hộ được hai luật này — chúng là luật của prompt — nên test giữ cho chúng không âm thầm
// rơi mất khi prompt được sửa.
public class BAChatDelegationRuleTests
{
    private const string ChatPromptKey = "BusinessAnalyst/requirement-chat.v4.md";

    [Fact]
    public void ChatPrompt_HandlesADelegatingUser()
    {
        var prompt = ReadPrompt(ChatPromptKey);

        Assert.Contains("Người dùng GIAO QUYỀN", prompt, StringComparison.Ordinal);
        // Nhớ cho cả buổi: không mở chủ đề sau bằng chặng 1.
        Assert.Contains("đừng mở bằng chặng 1", prompt, StringComparison.Ordinal);
        // Gom đề xuất vào một lượt multiSelect — mỗi chip vẫn là một chữ ký.
        Assert.Contains("gom các đề xuất còn lại vào MỘT lượt", prompt, StringComparison.Ordinal);
        Assert.Contains("thông lệ của ngành", prompt, StringComparison.Ordinal);
        Assert.Contains("Phản biện khi họ chọn một phương án có hệ quả xấu", prompt, StringComparison.Ordinal);
        // Luật gốc "mỗi đề xuất gỡ MỘT điểm đau" vẫn đứng nguyên — ngoại lệ chỉ đổi số lượt, không đổi chữ ký.
        Assert.Contains("mỗi đề xuất gỡ MỘT điểm đau", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void ChatPrompt_DoesNotBlockADocumentRevisionTurnWithQuestions()
    {
        var prompt = ReadPrompt(ChatPromptKey);

        Assert.Contains("LƯỢT YÊU CẦU SỬA TÀI LIỆU", prompt, StringComparison.Ordinal);
        // Câu mở đầu của lượt ghi chú Brief phải khớp NGUYÊN VĂN câu ReviseBriefFromNotesUseCase ghi vào
        // transcript (Text.resx) — lệch là model không nhận ra lượt này.
        Assert.Contains("Tôi đã xem bản mô tả sản phẩm (Product Brief) và muốn chỉnh các điểm sau:", prompt, StringComparison.Ordinal);
        Assert.Contains("không hỏi gì cả khi người dùng đã viết \"không cần hỏi lại\"", prompt, StringComparison.Ordinal);
    }

    private static string ReadPrompt(string promptKey)
    {
        var relative = promptKey.Replace('/', Path.DirectorySeparatorChar);

        var fromBin = Path.Combine(AppContext.BaseDirectory, "Prompts", relative);
        if (File.Exists(fromBin))
            return File.ReadAllText(fromBin);

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "Prompts", relative);
            if (File.Exists(candidate))
                return File.ReadAllText(candidate);
        }

        throw new FileNotFoundException($"Prompt {promptKey} not found.");
    }
}
