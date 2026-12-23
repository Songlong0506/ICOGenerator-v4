using System.Text;
using System.Text.Json;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Domain;
using ICOGenerator.Services.Llm;
using ICOGenerator.Services.Llm.CallLogs;
using ICOGenerator.Services.Prompts;
using ICOGenerator.Services.Requirements.Chat;
using ICOGenerator.Services.Requirements.Coverage;
using ICOGenerator.Services.Requirements.Gates;
using ICOGenerator.Services.Requirements.Ux;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;

namespace ICOGenerator.Services.Requirements.Maps;

/// <summary>
/// Lượt SOẠN BẢNG PHÂN QUYỀN: BA tự suy quyền của từng vai trên từng TÁC VỤ của bản thiết kế UX từ hội thoại và
/// bảng luồng, rồi lưu thẳng vào <see cref="Project.PermissionMatrix"/>. Người dùng xem/sửa bảng ở popup mở từ nút
/// dưới panel tiến độ.
///
/// <para>
/// <b>Vì sao không bày bảng cho người dùng chốt.</b> Phần quyết định thật — vai nào làm bước nào, ai quản lý
/// danh mục nào, ai chỉ xem phần của mình — đã được hỏi trong hội thoại và chốt ở bảng luồng. Phần còn lại (CRUD
/// trên từng tác vụ) là hệ quả của những câu trả lời đó, và bắt người dùng rà lại cả ma trận là hỏi lần hai. Ô
/// nào hội thoại không cho căn cứ thì để trống (prompt <c>permission-matrix-draft.v1.md</c>): một quyền rộng hơn
/// thực tế đi thẳng vào tài liệu mà không ai gõ ra nó là lỗi nặng hơn một ô trống người dùng có thể điền ở popup.
/// </para>
///
/// <para>
/// <b>Chạy ở bước "Write Requirement"</b> (<see cref="DesignPreparationService"/>), ngay sau lượt thiết kế UX — các
/// DÒNG của bảng là các tác vụ của bản thiết kế, khoá theo ID tác vụ nên thiết kế lại màn hình không làm mất quyền
/// nào. <b>Fail-open:</b> lời gọi lỗi, hoặc không ra được bảng nào có vai trò, thì không ghi gì — Product Brief
/// không đọc bảng này, nên vòng soạn vẫn đi tiếp và lần bấm sau soạn lại.
/// </para>
/// </summary>
public class PermissionMatrixDraftService
{
    public const string PromptKey = "BusinessAnalyst/permission-matrix-draft.v1.md";

    private readonly AppDbContext _db;
    private readonly ILlmClient _llm;
    private readonly PromptTemplateService _prompts;

    public PermissionMatrixDraftService(AppDbContext db, ILlmClient llm, PromptTemplateService prompts)
    {
        _db = db;
        _llm = llm;
        _prompts = prompts;
    }

    /// <summary>
    /// Soạn bảng nếu cần. Hai đường:
    /// <list type="bullet">
    ///   <item><b>Lần đầu</b> (<see cref="PermissionMatrixGate.ShouldDraft(Project)"/>) — cả bảng, mỗi tác vụ một dòng.</item>
    ///   <item><b>Bổ sung</b> — tác vụ mới (<see cref="PermissionMatrixGate.MissingTasks"/>) thêm DÒNG, vai mới
    ///   (<see cref="PermissionMatrixGate.MissingRoles"/>) thêm CỘT trên mọi tác vụ; mọi ô đang lưu giữ nguyên.</item>
    /// </list>
    /// <paramref name="project"/> phải là entity ĐANG ĐƯỢC TRACK.
    /// </summary>
    public async Task<PermissionMatrixOutcome> UpdateAsync(Project project, Agent ba, AiModel model, CancellationToken cancellationToken = default)
    {
        var first = PermissionMatrixGate.ShouldDraft(project);
        var missing = first ? new List<UxTask>() : PermissionMatrixGate.MissingTasks(project);
        var newRoles = first ? new List<string>() : PermissionMatrixGate.MissingRoles(project);
        if (!first && missing.Count == 0 && newRoles.Count == 0)
            return PermissionMatrixOutcome.Unchanged;

        var blueprint = UxBlueprintBuilder.Parse(project.UxBlueprint);
        var turns = await _db.AgentConversations
            .AsNoTracking()
            .Where(c => c.ProjectId == project.Id)
            .OrderBy(c => c.CreatedAt)
            .ThenBy(c => c.Id)
            .ToListAsync(cancellationToken);

        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, _prompts.Get(PromptKey)),
            new(ChatRole.User, RenderInput(project, blueprint, first ? null : missing, newRoles, turns))
        };

        var (callResult, draft) = await _llm.ChatStructuredAsync<PermissionMatrixDraft>(
            model, messages, new ModelCallLogContext(project.Id, ba, first ? "BAPermissionMatrixDraft" : "BAPermissionMatrixPatch"),
            cancellationToken: cancellationToken);
        if (!callResult.IsSuccess)
            return PermissionMatrixOutcome.Failed;

        // Builder là chốt chặn tất định: dòng = tác vụ của bản thiết kế (dòng trỏ vào tác vụ không có thật bị bỏ,
        // tác vụ bị quên vẫn có dòng ở trạng thái chưa ai có quyền), mọi dòng đủ mọi vai, và chỉ ô có TRÍCH DẪN
        // mới được khóa. Đường bổ sung giữ nguyên mọi dòng đang lưu (tham số keep).
        // Lượt không nêu được quyền nào thì để lần bấm sau soạn lại: ghi cột/dòng rỗng xuống là cổng coi như đã soạn.
        var draftedRoles = PermissionMatrixBuilder.CollectRoles(draft?.Rows);
        if (draftedRoles.Count == 0)
            return PermissionMatrixOutcome.Failed;

        // Bộ cột do code quyết: vai của bảng (lần đầu: vai model nêu) rồi tới vai của luồng/tác vụ còn thiếu — model
        // quên một vai thì vai đó vẫn có cột để người dùng thấy và điền.
        var columns = first
            ? draftedRoles.Concat(UxRoles.Collect(project.FlowMap, blueprint.Tasks, null)
                .Where(role => !draftedRoles.Any(r => PermissionMatrixBuilder.SameRole(r, role))))
            : PermissionMatrixBuilder.Roles(project.PermissionMatrix).Concat(newRoles);

        var existing = PermissionMatrixBuilder.Parse(project.PermissionMatrix);
        var rows = PermissionMatrixBuilder.Build(
            draft?.Rows, blueprint,
            roles: columns.ToList(),
            keep: first ? null : existing);
        if (rows.Count == 0)
            return PermissionMatrixOutcome.Failed;

        project.PermissionMatrix = JsonSerializer.Serialize(rows);
        await _db.SaveChangesAsync(cancellationToken);
        return first ? PermissionMatrixOutcome.Drafted : PermissionMatrixOutcome.Patched;
    }

    private static string RenderInput(Project project, UxBlueprint blueprint, IReadOnlyList<UxTask>? only, IReadOnlyList<string> newRoles,
        IReadOnlyList<AgentConversation> turns)
    {
        var sb = new StringBuilder();
        if (only == null)
        {
            sb.AppendLine("## Các tác vụ của ứng dụng (MỖI tác vụ là MỘT dòng của bảng — chép đúng ID vào `taskId`)");
            sb.AppendLine("Mỗi dòng: ID | màn hình đặt tác vụ | tác vụ [loại] · người làm theo luồng · bước luồng nó phụ trách");
            sb.AppendLine(UxBlueprintRenderer.RenderTasksForPermission(blueprint));
        }
        else
        {
            if (only.Count > 0)
            {
                sb.AppendLine("## Các tác vụ MỚI cần thêm dòng (bảng đã có cho các tác vụ khác — chép đúng ID vào `taskId`, nêu quyền của MỌI vai)");
                sb.AppendLine(UxBlueprintRenderer.RenderTasksForPermission(blueprint, only));
            }
            if (newRoles.Count > 0)
            {
                if (only.Count > 0)
                    sb.AppendLine();
                sb.AppendLine($"## Các VAI MỚI cần thêm cột: {string.Join(", ", newRoles)}");
                sb.AppendLine("Bảng đang có chưa có các vai này. Rà các tác vụ ĐÃ CÓ dưới đây và trả dòng cho mỗi tác vụ mà một vai mới được làm; trong `grants` chỉ nêu các vai mới — ô của các vai khác giữ nguyên như bảng.");
                sb.AppendLine(UxBlueprintRenderer.RenderTasksForPermission(blueprint, blueprint.Tasks.Where(t => !only.Contains(t))));
            }
            var current = PermissionMatrixBuilder.RenderConfirmedBlock(project.PermissionMatrix);
            if (!string.IsNullOrWhiteSpace(current))
            {
                sb.AppendLine();
                sb.AppendLine("## Bảng phân quyền đang có (giữ nhất quán với nó — cùng vai, cùng cách dùng phạm vi dữ liệu)");
                sb.AppendLine(current.Trim());
            }
        }

        var flows = FlowMapBuilder.RenderBlock(project.FlowMap);
        if (!string.IsNullOrWhiteSpace(flows))
        {
            sb.AppendLine();
            sb.AppendLine("## Bảng luồng nghiệp vụ (BA ráp từ hội thoại — ai làm bước nào)");
            sb.AppendLine(flows.Trim());
        }

        var roles = CoverageMapParser.KnownOf(CoverageMapParser.Parse(project.RequirementCoverageMap), CoverageGroupKey.Roles);
        sb.AppendLine();
        sb.AppendLine("## Điều đã ghi nhận về «Đối tượng người dùng & vai trò»");
        sb.AppendLine(roles.Count > 0 ? string.Join("\n", roles.Select(k => "- " + k)) : "(chưa ghi gì)");

        sb.AppendLine();
        sb.AppendLine("## Hội thoại");
        // Lượt ⚠️ (lời gọi LLM lỗi) và cặp hỏi–đáp ngoài phạm vi không chở yêu cầu nào — xem
        // ConversationTurnRenderer.CarriesNoRequirement.
        ConversationTurnRenderer.AppendRequirementTurns(sb, turns);

        return sb.ToString();
    }
}

/// <summary>Kết quả của <see cref="PermissionMatrixDraftService.UpdateAsync"/>.</summary>
public enum PermissionMatrixOutcome
{
    /// <summary>Không có gì phải soạn (bảng đã phủ mọi tác vụ và mọi vai, hoặc chưa có bản thiết kế).</summary>
    Unchanged,

    /// <summary>Vừa soạn cả bảng lần đầu.</summary>
    Drafted,

    /// <summary>Vừa bổ sung dòng cho các tác vụ mới và/hoặc cột cho các vai mới.</summary>
    Patched,

    /// <summary>Lời gọi lỗi hoặc không ra được dòng nào — không ghi gì.</summary>
    Failed
}
