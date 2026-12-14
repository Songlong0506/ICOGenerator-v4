using System.Text;
using System.Text.Json;
using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Domain;
using ICOGenerator.Services.Llm;
using ICOGenerator.Services.Llm.CallLogs;
using ICOGenerator.Services.Prompts;
using ICOGenerator.Services.Requirements.Chat;
using ICOGenerator.Services.Requirements.Coverage;
using Microsoft.Extensions.AI;

namespace ICOGenerator.Services.Requirements.Ux;

/// <summary>
/// Lượt MÔ HÌNH DỮ LIỆU của bản thiết kế UX: soạn các trường (<see cref="UxObject.Fields"/>) cho từng đối tượng
/// của danh mục, ngay sau lượt danh mục và trước lượt thiết kế màn hình (<see cref="UxDesignService.PrepareAsync"/>).
///
/// <para>
/// <b>Vì sao một lượt riêng.</b> Trước đây đối tượng chỉ mang một ƯỚC LƯỢNG "số trường", còn trường cụ thể do
/// từng lô màn hình của spec tự nghĩ ra — cùng một bản ghi mang ba bộ trường ở ba màn, và bước Architecture
/// phải đoán bảng dữ liệu từ màn hình. Một lượt riêng cho ra MỘT danh sách trường mà spec (§6e), POC và
/// Architecture cùng đọc; số ô nhập (căn cứ modal hay trang riêng) thành con số tính ra.
/// </para>
///
/// <para>
/// <b>Fail-open.</b> Lời gọi lỗi ⇒ giữ nguyên trường đang có và không chặn bước "Write Requirement" — thiếu bảng
/// trường thì spec quay về cách cũ (lô màn hình tự chọn trường), còn chặn cả bước vì một bảng phụ là đổi một thiếu
/// sót nhỏ lấy một lỗi lớn. <see cref="DesignPreparationService"/> báo cho người dùng khi còn đối tượng chưa có trường.
/// </para>
///
/// <para>
/// <b>Phản biện một vòng.</b> <see cref="UxDataModelLint"/> chấm; còn lỗi thì đưa đúng danh sách lỗi lại cho model
/// sửa một lần (giữ bản ít lỗi hơn), phần còn sót được <see cref="UxDataModelBuilder.Repair"/> vá tất định.
/// </para>
/// </summary>
public class UxDataModelService
{
    public const string PromptKey = "BusinessAnalyst/ux-data-model.v1.md";
    public const string Purpose = "BAUxDataModel";
    public const string RevisionPurpose = "BAUxDataModelRevision";

    private readonly ILlmClient _llm;
    private readonly PromptTemplateService _prompts;

    public UxDataModelService(ILlmClient llm, PromptTemplateService prompts)
    {
        _llm = llm;
        _prompts = prompts;
    }

    /// <summary>
    /// Soạn/cập nhật trường cho mọi đối tượng của <paramref name="inventory"/> (sửa tại chỗ). Trả false khi lời
    /// gọi đầu lỗi hoặc ném lỗi — <paramref name="inventory"/> khi đó giữ nguyên trường đã có.
    /// </summary>
    public async Task<bool> DraftAsync(
        Project project, UxBlueprint inventory, IReadOnlyList<AgentConversation> turns,
        Agent ba, AiModel model, CancellationToken cancellationToken = default)
    {
        if (inventory.Objects.Count == 0)
            return true;

        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, _prompts.Get(PromptKey)),
            new(ChatRole.User, RenderInput(project, inventory.Objects, turns))
        };

        try
        {
            return await DraftCoreAsync(project, inventory, ba, model, messages, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Fail-open như lời gọi lỗi: giữ trường đã có; cổng UxDesignGate.MissingDataModel cho lần bấm sau
            // soạn lại đối tượng còn thiếu trường.
            return false;
        }
    }

    private async Task<bool> DraftCoreAsync(
        Project project, UxBlueprint inventory, Agent ba, AiModel model, List<ChatMessage> messages,
        CancellationToken cancellationToken)
    {
        var (call, draft) = await _llm.ChatStructuredAsync<UxDataModelDraft>(
            model, messages, new ModelCallLogContext(project.Id, ba, Purpose), cancellationToken: cancellationToken);
        if (!call.IsSuccess || draft == null)
            return false;

        var best = Apply(inventory.Objects, draft);
        var bestErrors = UxBlueprintLint.Errors(UxDataModelLint.Check(best));

        if (bestErrors.Count > 0)
        {
            messages.Add(new ChatMessage(ChatRole.Assistant, call.Content ?? JsonSerializer.Serialize(draft)));
            messages.Add(new ChatMessage(ChatRole.User, RevisionDemand(bestErrors)));
            var (revisionCall, revised) = await _llm.ChatStructuredAsync<UxDataModelDraft>(
                model, messages, new ModelCallLogContext(project.Id, ba, RevisionPurpose), cancellationToken: cancellationToken);
            if (revisionCall.IsSuccess && revised != null)
            {
                var candidate = Apply(inventory.Objects, revised);
                var candidateErrors = UxBlueprintLint.Errors(UxDataModelLint.Check(candidate));
                if (candidateErrors.Count <= bestErrors.Count)
                    best = candidate;
            }
        }

        UxDataModelBuilder.Repair(best);
        inventory.Objects = best;
        return true;
    }

    // Gộp vào một BẢN SAO để bản tốt hơn được chọn mà không bản nào làm bẩn bản kia.
    private static List<UxObject> Apply(IReadOnlyList<UxObject> objects, UxDataModelDraft draft)
    {
        var copy = objects.Select(o => new UxObject
        {
            Name = o.Name,
            Description = o.Description,
            IsCatalog = o.IsCatalog,
            States = o.States.ToList(),
            HasLineItems = o.HasLineItems,
            IsDocument = o.IsDocument,
            IsScheduled = o.IsScheduled,
            Shape = o.Shape,
            FieldCount = o.FieldCount,
            DesignedFieldCount = o.DesignedFieldCount,
            Fields = UxDataModelBuilder.Clone(o.Fields),
            RemovedFields = o.RemovedFields.ToList()
        }).ToList();
        UxDataModelBuilder.Merge(copy, draft);
        return copy;
    }

    public static string RenderInput(Project project, IReadOnlyList<UxObject> objects, IReadOnlyList<AgentConversation> turns)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Dự án: {project.Name}");
        if (!string.IsNullOrWhiteSpace(project.Description))
            sb.AppendLine($"Mô tả: {RequirementText.OneLine(project.Description)}");

        sb.AppendLine();
        sb.AppendLine("## Danh mục đối tượng (MỖI đối tượng một phần tử trong `objects`, chép đúng tên)");
        foreach (var obj in objects)
        {
            sb.AppendLine($"* {obj.Name}" + (obj.IsCatalog ? " [danh mục]" : string.Empty)
                + (obj.IsDocument ? " [tài liệu]" : string.Empty)
                + (obj.IsScheduled ? " [lịch]" : string.Empty)
                + UxDataShapes.Tag(UxDataShapes.Of(obj))
                + (obj.HasLineItems ? " [có dòng chi tiết]" : string.Empty)
                + (obj.Description.Length > 0 ? $" — {obj.Description}" : string.Empty)
                + (obj.States.Count > 0 ? $" · trạng thái: {string.Join(" → ", obj.States)}" : string.Empty));
            if (obj.RemovedFields.Count > 0)
                sb.AppendLine($"  Người dùng đã XOÁ (không đề xuất lại): {string.Join(", ", obj.RemovedFields)}");
            if (obj.Fields.Count == 0)
                continue;
            sb.AppendLine("  Trường ĐANG CÓ (giữ đúng tên):");
            foreach (var field in obj.Fields)
                sb.AppendLine("  - " + Describe(field));
        }

        var coverage = CoverageMapParser.Parse(project.RequirementCoverageMap);
        foreach (var (key, title) in new[]
                 {
                     (CoverageGroupKey.Data, "Dữ liệu / danh mục chính"),
                     (CoverageGroupKey.Rules, "Quy tắc nghiệp vụ")
                 })
        {
            var known = coverage.FirstOrDefault(x => x.Key == key)?.Known ?? Array.Empty<string>();
            if (known.Count == 0)
                continue;
            sb.AppendLine();
            sb.AppendLine($"## Điều đã ghi nhận về «{title}»");
            foreach (var k in known)
                sb.AppendLine("- " + k);
        }

        sb.AppendLine();
        sb.AppendLine("## Hội thoại");
        foreach (var t in turns.Where(t => !ConversationTurnRenderer.CarriesNoRequirement(t)))
            sb.AppendLine($"- {ConversationTurnRenderer.Render(t)}");

        return sb.ToString();
    }

    /// <summary>Một trường đang có, một dòng — đủ để model chép lại đúng tên và thấy ràng buộc hiện tại.</summary>
    private static string Describe(UxField field)
    {
        var parts = new List<string> { field.Type };
        if (field.Required) parts.Add("required");
        if (field.Unique) parts.Add("unique");
        if (field.System) parts.Add("system");
        if (field.MaxLength is { } len) parts.Add($"max {len} chars");
        if (field.Min is { } min) parts.Add($"min {min}");
        if (field.Max is { } max) parts.Add($"max {max}");
        if (field.Format.Length > 0) parts.Add($"format {field.Format}");
        if (field.Options.Count > 0) parts.Add($"options: {string.Join(" / ", field.Options)}");
        if (field.Reference.Length > 0) parts.Add($"→ {field.Reference}");
        if (field.Formula.Length > 0) parts.Add($"= {field.Formula}");
        return $"{field.Name} ({string.Join(", ", parts)})" + (field.EditedByUser ? " [người dùng đã sửa]" : string.Empty);
    }

    public static string RevisionDemand(IReadOnlyList<UxFinding> errors)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Mô hình dữ liệu vừa rồi còn các LỖI dưới đây (hệ thống kiểm tự động). Sửa HẾT, rồi trả lại TOÀN BỘ danh sách trường của mọi đối tượng theo đúng định dạng cũ — không chỉ phần sửa.");
        foreach (var error in errors)
            sb.AppendLine($"- [{error.Code}] {error.Message}");
        return sb.ToString();
    }
}
