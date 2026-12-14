using System.Reflection;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Requirements.Chat;
using ICOGenerator.Services.Requirements.Maps;
using ICOGenerator.Services.Requirements.Ux;
using Xunit;

namespace ICOGenerator.Tests.Requirements;

// Các bảng của dự án (luồng, thiết kế màn hình, phân quyền) đều do BA soạn ngầm bằng prompt riêng
// (flow-map-draft / ux-inventory / ux-blueprint / permission-matrix-draft), không qua lượt chat. Trước đó nửa
// LUẬT của chúng từng sống ở HAI chỗ — chuỗi C# trong BAChatPromptBlocks và một bản thứ hai trong
// requirement-chat.v4.md — và hai bản đã trôi lệch nhau đúng theo cách docs/llm-and-prompts.md đã cảnh báo:
// bản C# bắt model điền `evidence` cho từng bước bảng luồng, một trường KHÔNG tồn tại trên bước luồng nên bị
// bỏ lúc parse. Bộ test này giữ ba thứ:
//
//  1. Mỗi đặc tả trường chỉ còn MỘT bản, và nó không quay lại prompt nền.
//  2. Prompt của một bảng chỉ bắt điền `evidence` khi contract của bảng đó THẬT SỰ có trường ấy.
//  3. Lượt chat không bày bảng nào: prompt nền không còn trường bảng, và khối bảng luồng đính vào lượt chat
//     nói rõ đó là bản BA tổng hợp, không phải lời người dùng.
public class InterviewTablePromptTests
{
    private const string ChatPromptKey = "BusinessAnalyst/requirement-chat.v4.md";

    // Đặc tả trường của một bảng chỉ được sống ở MỘT chỗ. Mỗi token dưới đây là một ô đặc thù của đúng một
    // bảng; thấy nó ở hai file (hoặc quay lại prompt nền) nghĩa là bản sao thứ hai đã mọc lại.
    [Theory]
    [InlineData("flowSteps")]
    [InlineData("grants")]
    [InlineData("errorMessage")]
    public void FieldSpec_LivesInExactlyOnePrompt(string token)
    {
        var owners = PromptFiles()
            .Where(f => File.ReadAllText(f.Value).Contains(token, StringComparison.Ordinal))
            .Select(f => f.Key)
            .ToList();

        Assert.Single(owners);
        Assert.DoesNotContain(ChatPromptKey, owners);
    }

    // Bảng có `Evidence` trên contract thì prompt PHẢI dạy cách điền; bảng không có thì prompt phải nói
    // thẳng là không có, vì "im lặng" chính là chỗ bản C# cũ tự dựng ra một trường không tồn tại.
    [Theory]
    [InlineData(typeof(PermissionGrant), PermissionMatrixDraftService.PromptKey)]
    public void TablesWithEvidence_TeachHowToFillIt(Type row, string promptKey)
    {
        Assert.NotNull(row.GetProperty("Evidence", BindingFlags.Public | BindingFlags.Instance));
        Assert.Contains("`evidence`", ReadPrompt(promptKey), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(FlowMapDraftService.PromptKey, typeof(FlowDraftRow), typeof(FlowDraftStep))]
    [InlineData(FlowMapDraftService.PromptKey, typeof(FlowMapRow), typeof(FlowMapStep))]
    [InlineData(UxDesignService.BlueprintPromptKey, typeof(UxScreen), typeof(UxAction))]
    public void TablesWithoutEvidence_SayThatOutLoud(string promptKey, Type row, Type child)
    {
        Assert.Null(row.GetProperty("Evidence", BindingFlags.Public | BindingFlags.Instance));
        Assert.Null(child.GetProperty("Evidence", BindingFlags.Public | BindingFlags.Instance));

        Assert.Contains("KHÔNG có trường `evidence`", ReadPrompt(promptKey), StringComparison.Ordinal);
    }

    // Lượt chat không bày bảng: prompt nền không còn trường bảng, không còn con trỏ tới khối "LƯỢT NÀY: BÀY
    // BẢNG", và nói thẳng rằng định ra luồng chính / ngoại lệ là việc của BA.
    [Fact]
    public void ChatPrompt_HasNoTableField_AndOwnsTheFlowsAsTheBAsJob()
    {
        var prompt = ReadPrompt(ChatPromptKey);

        Assert.DoesNotContain("flowMap", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("## LƯỢT NÀY: BÀY BẢNG", prompt, StringComparison.Ordinal);
        Assert.Contains("LUỒNG CHÍNH VÀ LUỒNG NGOẠI LỆ LÀ VIỆC CỦA BẠN", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("\"permissionMatrix\": []", prompt, StringComparison.Ordinal);
    }

    // Bảng luồng đính vào lượt chat là suy diễn của BA. Một nhãn kiểu "người dùng ĐÃ CHỐT" biến nó thành lời
    // người dùng, rồi BA dựa vào đó để bác chính người dùng.
    [Fact]
    public void DraftedFlowBlock_SaysItIsTheBAsSynthesis_NotTheUsersWords()
    {
        Assert.Contains("KHÔNG phải lời người dùng", BAChatPromptBlocks.DraftedFlowMap, StringComparison.Ordinal);
        Assert.DoesNotContain("ĐÃ CHỐT", BAChatPromptBlocks.DraftedFlowMap, StringComparison.Ordinal);
        Assert.Contains("lời người dùng", BAChatPromptBlocks.DraftedFlowMap, StringComparison.Ordinal);
    }

    // ── Lệnh cấm hỏi lẻ của hai nhóm không-hỏi ───────────────────────────────────────────────────────
    //
    // Cùng bất biến "một việc, một đặc tả" như trên, cho một khối khác: lệnh cấm hỏi lẻ nhóm «Phân quyền
    // theo nghiệp vụ» / «Thông báo / nhắc nhở». Chỗ duy nhất của nó là hai hằng trong
    // BAChatPromptBlocks, KHÔNG phải prompt nền — và lý do không chỉ là trôi lệch:
    //
    //  * Lệnh cấm phân quyền là MỘT NHÁNH trạng thái (chưa có bảng / đã có bảng). Prompt nền vào MỌI lượt,
    //    nên một bản sao ở đó chọi thẳng với khối "bảng ĐÃ CHỐT". Lệnh cấm thông báo đứng cạnh nó, cùng
    //    khuôn "cấm gì / vẫn PHẢI hỏi gì" — xem doc của BAChatPromptBlocks.
    //  * Bản sao đó đã từng trôi lệch thật: prompt nền có ngoại lệ "trừ orgUnit và nhân sự — đồng bộ từ
    //    COMPAS", hằng C# thì không. Nay ngoại lệ ấy nằm trong hằng, và prompt nền chỉ còn con trỏ.
    [Theory]
    [InlineData("mỗi vai trò được xem và thao tác những gì")]
    [InlineData("vai X còn được làm gì nữa không")]
    [InlineData("cứ vậy đã, có gì tôi bổ sung sau")]
    [InlineData("vai trò nào cần nhận email")]
    [InlineData("sự kiện nào cần gửi thông báo")]
    [InlineData("ai cần được CC")]
    public void DeferredBan_LivesInTheConditionalBlock_NotTheChatPrompt(string token)
    {
        var deferred = BAChatPromptBlocks.PermissionMatrixDeferred + "\n" + BAChatPromptBlocks.NotificationDeferred;

        Assert.Contains(token, deferred, StringComparison.Ordinal);
        Assert.DoesNotContain(token, ReadPrompt(ChatPromptKey), StringComparison.Ordinal);
    }

    // Vế "vẫn PHẢI hỏi như thường" đi theo lệnh cấm và phải nằm CÙNG chỗ với nó: cấm mà không nói rõ phần
    // nào còn phải hỏi thì model đọc thành "khỏi hỏi gì về hai nhóm này nữa" — mà quyền định hình LUỒNG và
    // các TRẠNG THÁI của đối tượng thì hoãn xuống cuối buổi là tự bịt mắt suốt cả buổi.
    [Fact]
    public void DeferredBan_NamesWhatStillMustBeAsked()
    {
        Assert.Contains("Vẫn PHẢI hỏi như thường", BAChatPromptBlocks.PermissionMatrixDeferred, StringComparison.Ordinal);
        Assert.Contains("LUỒNG", BAChatPromptBlocks.PermissionMatrixDeferred, StringComparison.Ordinal);
        Assert.Contains("COMPAS", BAChatPromptBlocks.PermissionMatrixDeferred, StringComparison.Ordinal);

        Assert.Contains("Vẫn PHẢI hỏi như thường", BAChatPromptBlocks.NotificationDeferred, StringComparison.Ordinal);
        Assert.Contains("TRẠNG THÁI", BAChatPromptBlocks.NotificationDeferred, StringComparison.Ordinal);
    }

    // Cái ở lại prompt nền: một con trỏ tới khối điều kiện, gọi đúng tiêu đề của nó.
    [Fact]
    public void ChatPrompt_KeepsOnlyThePointerToTheDeferredBlock()
    {
        var prompt = ReadPrompt(ChatPromptKey);

        Assert.Contains("Phân quyền — đừng hỏi lẻ", prompt, StringComparison.Ordinal);

        // Con trỏ chỉ đúng chỗ khi tiêu đề hai bên khớp nhau.
        foreach (var block in new[] { BAChatPromptBlocks.PermissionMatrixDeferred, BAChatPromptBlocks.NotificationDeferred })
        {
            var heading = block.Split('\n')[0].TrimStart('#', ' ');
            Assert.Contains(heading, prompt, StringComparison.Ordinal);
        }
    }

    // ── Thiết kế màn hình là việc của BA ────────────────────────────────────────────────────────────
    //
    // Ca thật (dự án Locker): sau khi bảng màn hình đã chốt, người dùng thêm trạng thái Need Clean (FCM thu
    // hồi tủ ⇒ Need Clean, dọn xong bấm "Đã clean" ⇒ Available). Khối ngữ cảnh lúc đó cấm BA "thêm chức năng
    // ngoài các chức năng dưới đây", nên lối thoát duy nhất của BA là hỏi ngược *"Nút «Thu hồi tủ» và nút
    // «Đã clean» nên đặt ở màn hình nào?"* + ba chip tên màn hình — bắt người đi thuê BA tự thiết kế hộ.
    // Hai chỗ giữ cho câu đó không quay lại: luật ở prompt nền, và khối phạm vi màn hình đã chốt.
    [Fact]
    public void ChatPrompt_ForbidsAskingTheUserForScreenDesign()
    {
        var prompt = ReadPrompt(ChatPromptKey);

        Assert.Contains("Không hỏi người dùng về THIẾT KẾ GIAO DIỆN", prompt, StringComparison.Ordinal);
        Assert.Contains("nên đặt ở màn hình nào?", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void ConfirmedUxBlueprintBlock_ForbidsAskingPlacement_AndNoLongerForbidsNewFunctions()
    {
        Assert.Contains("KHÔNG hỏi người dùng", BAChatPromptBlocks.ConfirmedUxBlueprint, StringComparison.Ordinal);
        Assert.Contains("hỏi NGHIỆP VỤ", BAChatPromptBlocks.ConfirmedUxBlueprint, StringComparison.Ordinal);

        var block = UxBlueprintRenderer.RenderChatBlock(UxBlueprintBuilder.Serialize(new UxBlueprint
        {
            Tasks = { new UxTask { Id = "T-01", Name = "Thu hồi tủ", Placed = true } },
            Screens =
            {
                new UxScreen { Id = "S-01", Name = "Locker List", Actions = { new UxAction { Task = "T-01", Label = "Thu hồi tủ" } } }
            }
        }))!;

        // Bản thiết kế là của BA/UiUx: khối nói thẳng điều đó, để không tầng nào trích nó làm lời người dùng.
        Assert.Contains("KHÔNG phải lời người dùng", block, StringComparison.Ordinal);
        Assert.DoesNotContain("KHÔNG thêm chức năng", block, StringComparison.Ordinal);
        Assert.DoesNotContain("NGƯỜI DÙNG CHỐT", block, StringComparison.Ordinal);
    }

    private static Dictionary<string, string> PromptFiles()
    {
        var keys = new[]
        {
            ChatPromptKey,
            FlowMapDraftService.PromptKey,
            UxDesignService.InventoryPromptKey,
            UxDesignService.BlueprintPromptKey,
            PermissionMatrixDraftService.PromptKey,
            UxDataModelService.PromptKey,
        };

        return keys.ToDictionary(k => k, PromptPath, StringComparer.Ordinal);
    }

    // Cùng cách tìm Prompts/ như BAChatScopeConflictRuleTests: ưu tiên bản copy trong bin, không có thì đi
    // ngược lên repo root.
    private static string PromptPath(string promptKey)
    {
        var relative = promptKey.Replace('/', Path.DirectorySeparatorChar);

        var fromBin = Path.Combine(AppContext.BaseDirectory, "Prompts", relative);
        if (File.Exists(fromBin))
            return fromBin;

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "Prompts", relative);
            if (File.Exists(candidate))
                return candidate;
        }

        throw new FileNotFoundException("Không tìm thấy prompt " + promptKey + " từ " + AppContext.BaseDirectory);
    }

    private static string ReadPrompt(string promptKey) => File.ReadAllText(PromptPath(promptKey));
}
