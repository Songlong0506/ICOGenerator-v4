using System.Text;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Services.Llm;
using ICOGenerator.Services.Llm.CallLogs;
using ICOGenerator.Services.Prompts;
using ICOGenerator.Services.Requirements.Chat;
using ICOGenerator.Services.Requirements.Coverage;
using ICOGenerator.Services.Requirements.Gates;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;

namespace ICOGenerator.Services.Requirements.Maps;

/// <summary>Kết quả của lượt ráp bảng luồng.</summary>
public enum FlowMapDraftOutcome
{
    /// <summary>Hội thoại không có lượt mới kể từ lần ráp gần nhất — không gọi model.</summary>
    Unchanged,

    /// <summary>Đã ráp và lưu bảng mới.</summary>
    Drafted,

    /// <summary>Lời gọi lỗi, hoặc model không trả luồng nào dùng được — không ghi gì.</summary>
    Failed
}

/// <summary>
/// Lượt RÁP BẢNG LUỒNG: BA đọc hội thoại, ráp các luồng nghiệp vụ của ứng dụng mới (luồng chính + ngoại lệ) thành
/// <see cref="FlowMapRow"/>[] và lưu vào <see cref="Project.FlowMap"/>. Bước ĐẦU của phần thiết kế ở "Write
/// Requirement" (<see cref="DesignPreparationService"/>), vì mọi thứ sau trỏ về bước luồng.
///
/// <para>
/// <b>Vì sao người dùng không rà bảng này.</b> Bảng luồng từng được bày trong chat cho người dùng sửa/bỏ từng bước
/// rồi bấm gửi — và khi chạy thử, mọi người dùng đều gửi ngay, không sửa gì. Cổng rà soát bị bấm qua còn tệ hơn
/// không có cổng: nó đóng dấu "đã duyệt" lên bản BA tự hiểu. Định nghĩa có bao nhiêu luồng chính, bao nhiêu ngoại
/// lệ là việc của BA; việc của người dùng là cung cấp yêu cầu, và việc làm rõ nằm ở hội thoại (BA hỏi, đào ngoại lệ,
/// đề xuất quy trình tối ưu cho họ gật). Chỗ họ đọc và đính chính luồng là mục «Luồng sử dụng điển hình» của
/// Product Brief (dựng từ chính bảng này) và bản demo ở POC Review — cả hai đều có đường sửa đổ về hội thoại.
/// </para>
///
/// <para>
/// <b>Ráp lại, không ráp mới.</b> Hội thoại có lượt mới (<see cref="FlowMapGate.ShouldDraft"/>) ⇒ ráp lại, đưa kèm
/// bảng đang có và đòi giữ nguyên văn bước không đổi: bản thiết kế UX nối với bước bằng CHỮ, nên viết lại một bước
/// không đổi là đẻ ra một tác vụ trùng. Cờ "làm ngoài phần mềm" của lượt thiết kế được chép sang bước giữ nguyên
/// chữ (<see cref="FlowMapBuilder.Build"/>).
/// </para>
///
/// <para>
/// <b>Fail-closed</b> (caller dừng vòng soạn): bản thiết kế, bảng phân quyền, spec và mục luồng của Brief đều đứng
/// trên bảng này, nên thiết kế khi chưa có nó là thiết kế thiếu nguồn tác vụ lõi, và thiết kế trên bản cũ là thiếu
/// đúng phần vừa kể thêm.
/// </para>
/// </summary>
public class FlowMapDraftService
{
    public const string PromptKey = "BusinessAnalyst/flow-map-draft.v1.md";

    private readonly AppDbContext _db;
    private readonly ILlmClient _llm;
    private readonly PromptTemplateService _prompts;

    public FlowMapDraftService(AppDbContext db, ILlmClient llm, PromptTemplateService prompts)
    {
        _db = db;
        _llm = llm;
        _prompts = prompts;
    }

    /// <summary>
    /// Ráp (lại) và lưu bảng luồng nếu bảng đang lưu đã cũ. <paramref name="project"/> phải là entity ĐANG ĐƯỢC
    /// TRACK và đã nạp <see cref="Project.Conversations"/> (số lượt là mốc của cổng, cùng cách đếm với lượt thiết kế UX).
    /// </summary>
    public async Task<FlowMapDraftOutcome> UpdateAsync(Project project, Agent ba, AiModel model, CancellationToken cancellationToken = default)
    {
        var turnCount = project.Conversations.Count;
        if (!FlowMapGate.ShouldDraft(project, turnCount))
            return FlowMapDraftOutcome.Unchanged;

        var turns = await _db.AgentConversations
            .AsNoTracking()
            .Where(c => c.ProjectId == project.Id)
            .OrderBy(c => c.CreatedAt)
            .ThenBy(c => c.Id)
            .ToListAsync(cancellationToken);

        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, _prompts.Get(PromptKey)),
            new(ChatRole.User, RenderInput(project, turns))
        };

        var (call, draft) = await _llm.ChatStructuredAsync<FlowMapDraft>(
            model, messages, new ModelCallLogContext(project.Id, ba, "BAFlowMapDraft"),
            cancellationToken: cancellationToken);
        if (!call.IsSuccess)
            return FlowMapDraftOutcome.Failed;

        var rows = FlowMapBuilder.Build(draft?.Flows, FlowMapBuilder.Parse(project.FlowMap));
        if (rows.Count == 0)
            return FlowMapDraftOutcome.Failed;

        project.FlowMap = FlowMapBuilder.Serialize(rows);
        project.FlowMapDraftedTurnCount = turnCount;
        await _db.SaveChangesAsync(cancellationToken);
        return FlowMapDraftOutcome.Drafted;
    }

    /// <summary>Các nhóm của bản đồ bao phủ mà một chuỗi bước đọc tới: ai, làm gì, hỏng thì sao, trạng thái nào, luật nào.</summary>
    private static readonly string[] Groups =
    {
        CoverageGroupKey.Roles,
        CoverageGroupKey.MainFlow,
        CoverageGroupKey.Exceptions,
        CoverageGroupKey.Lifecycle,
        CoverageGroupKey.Rules
    };

    internal static string RenderInput(Project project, IReadOnlyList<AgentConversation> turns)
    {
        var sb = new StringBuilder();

        // Bản đồ là bản cô đọng của buổi phỏng vấn dài: model đối chiếu nó với hội thoại thay vì tự lọc lại từ đầu.
        var map = CoverageMapParser.Parse(project.RequirementCoverageMap);
        sb.AppendLine("## Điều đã ghi nhận");
        foreach (var key in Groups)
        {
            var item = map.FirstOrDefault(x => x.Key == key);
            if (item == null)
                continue;
            sb.AppendLine($"### {item.Label}");
            sb.AppendLine(item.Known.Count > 0 ? string.Join("\n", item.Known.Select(k => "- " + k)) : "(chưa ghi gì)");
        }

        var current = FlowMapBuilder.RenderBlock(project.FlowMap);
        if (current != null)
        {
            sb.AppendLine();
            sb.AppendLine("## Bảng luồng đang có (CẬP NHẬT bảng này — giữ nguyên văn mọi luồng và bước hội thoại không đổi)");
            sb.AppendLine(current);
        }

        sb.AppendLine();
        sb.AppendLine("## Hội thoại");
        // Lượt ⚠️ (lời gọi LLM lỗi) và cặp hỏi–đáp ngoài phạm vi không chở yêu cầu nào — xem
        // ConversationTurnRenderer.CarriesNoRequirement.
        foreach (var t in turns.Where(t => !ConversationTurnRenderer.CarriesNoRequirement(t)))
            sb.AppendLine($"- {ConversationTurnRenderer.Render(t)}");

        return sb.ToString().TrimEnd();
    }
}
