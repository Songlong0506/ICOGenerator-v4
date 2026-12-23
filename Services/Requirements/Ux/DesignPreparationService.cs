using ICOGenerator.Domain;
using ICOGenerator.Localization;
using ICOGenerator.Services.Requirements.Gates;
using ICOGenerator.Services.Requirements.Maps;

namespace ICOGenerator.Services.Requirements.Ux;

/// <summary>
/// Phần THIẾT KẾ của bước "Write Requirement": đưa bảng luồng, bảng báo cáo, bản thiết kế UX và bảng phân quyền về
/// khớp hội thoại NGAY TRƯỚC khi soạn Product Brief — theo đúng thứ tự phụ thuộc <c>luồng → báo cáo → thiết kế →
/// phân quyền</c>. Luồng đứng đầu vì mọi thứ sau trỏ về bước luồng (mỗi tác vụ có ô "phục vụ bước nào").
///
/// <para>
/// <b>Vì sao ở đây chứ không trong buổi phỏng vấn.</b> Thiết kế giữa buổi là thiết kế trên một phạm vi còn trôi:
/// mỗi lần người dùng kể thêm một việc là một lượt chắt phạm vi rồi một lượt thiết kế lại. Tới lúc bấm nút thì cổng
/// readiness đã xác nhận mọi nhóm áp dụng <c>[RÕ]</c>, nên một lần ráp/thiết kế đọc trọn hội thoại là đủ. Bấm lại
/// mà hội thoại không có lượt mới thì không gọi model lần nào (<see cref="FlowMapGate.ShouldDraft"/>,
/// <see cref="UxDesignGate.IsStale"/>).
/// </para>
///
/// <para>
/// <b>Hai luật lỗi khác nhau, có chủ đích.</b> Luồng hoặc thiết kế lỗi ⇒ <b>fail-closed</b>: Brief đọc mục "Luồng
/// sử dụng điển hình" từ bảng luồng và "Các màn hình chính" từ bản thiết kế, còn bản thiết kế dựng tác vụ từ chính
/// các bước luồng — soạn khi thiếu một trong hai là soạn một tài liệu thiếu luồng hoặc thiếu màn hình. Trả false
/// để caller dừng, người dùng bấm "Thử lại". Phân quyền lỗi ⇒ <b>fail-open</b>: Brief không đọc bảng phân quyền (nó chỉ vào
/// <c>## 6b</c> của AI Design Spec, sinh sau khi duyệt), nên vòng soạn đi tiếp và lần bấm sau soạn bù. Bảng báo
/// cáo cũng fail-open: nó vốn được ráp trong buổi phỏng vấn, ở đây chỉ là lượt ráp bù.
/// </para>
/// </summary>
public class DesignPreparationService
{
    private readonly FlowMapDraftService _flowMap;
    private readonly ReportMapDraftService _reportMap;
    private readonly UxDesignService _uxDesign;
    private readonly PermissionMatrixDraftService _permissionMatrix;

    public DesignPreparationService(
        FlowMapDraftService flowMap, ReportMapDraftService reportMap, UxDesignService uxDesign, PermissionMatrixDraftService permissionMatrix)
    {
        _flowMap = flowMap;
        _reportMap = reportMap;
        _uxDesign = uxDesign;
        _permissionMatrix = permissionMatrix;
    }

    /// <summary>
    /// Chạy bốn lượt soạn theo thứ tự. Trả null khi xong; trả câu lỗi (đã báo lên tiến độ) khi bảng luồng hoặc bản
    /// thiết kế UX không dựng được — caller KHÔNG được soạn Brief.
    /// <paramref name="project"/> phải là entity ĐANG ĐƯỢC TRACK.
    /// </summary>
    /// <param name="onProgress">Callback (kind, message, detail) báo tiến độ live, cùng hình dạng với vòng soạn Brief.</param>
    public async Task<string?> PrepareAsync(
        Project project, Agent ba, AiModel model,
        Action<string, string, string?>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        void Report(string kind, string message) => onProgress?.Invoke(kind, message, null);
        string Fail(string key)
        {
            var message = Loc.T(key);
            Report("error", message);
            return message;
        }

        if (FlowMapGate.ShouldDraft(project, project.Conversations.Count))
        {
            Report("tool", Loc.T("DesignPreparationService.DraftingFlows"));
            FlowMapDraftOutcome flows;
            try
            {
                flows = await _flowMap.UpdateAsync(project, ba, model, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                flows = FlowMapDraftOutcome.Failed;
            }

            if (flows == FlowMapDraftOutcome.Failed)
            {
                // Có bảng từ lần bấm trước cũng dừng: thiết kế trên bản cũ là thiếu đúng phần vừa kể thêm.
                return Fail(FlowMapBuilder.IsDrafted(project.FlowMap)
                    ? "DesignPreparationService.FlowRedraftFailed"
                    : "DesignPreparationService.FlowDraftFailed");
            }
        }

        try
        {
            await _reportMap.UpdateAsync(project, ba, model, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Nuốt có chủ ý: lời gọi model lỗi đã có log ở ILlmClient; thiết kế vẫn chạy trên bảng đang có.
        }

        if (UxDesignGate.IsStale(project, project.Conversations.Count))
            Report("tool", Loc.T("DesignPreparationService.Designing"));

        var design = await _uxDesign.PrepareAsync(project, ba, model, cancellationToken);
        if (design == UxDesignOutcome.Failed)
        {
            // Đã có một bản thiết kế (lần bấm trước) mà lượt bổ sung lỗi: soạn Brief trên bản đó là soạn thiếu
            // đúng phần phạm vi vừa kể thêm — cùng luật fail-closed.
            return Fail(UxBlueprintBuilder.IsDesigned(project.UxBlueprint)
                ? "DesignPreparationService.RedesignFailed"
                : "DesignPreparationService.DesignFailed");
        }

        // Lượt mô hình dữ liệu là fail-open (UxDataModelService): đối tượng còn chưa có trường thì Brief vẫn được
        // soạn, nhưng bảng §6e và form của POC sẽ thiếu đúng đối tượng đó — nói ra để người dùng biết bấm lại
        // hoặc tự thêm ở bảng dữ liệu. Cổng UxDesignGate.MissingDataModel cho lần bấm sau soạn lại.
        var withoutFields = UxBlueprintBuilder.Parse(project.UxBlueprint).Objects
            .Where(o => o.Fields.Count == 0)
            .Select(o => $"«{o.Name}»")
            .ToList();
        if (withoutFields.Count > 0)
            Report("info", Loc.T("DesignPreparationService.DataModelMissing", string.Join(", ", withoutFields)));

        PermissionMatrixOutcome permissions;
        try
        {
            permissions = await _permissionMatrix.UpdateAsync(project, ba, model, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            permissions = PermissionMatrixOutcome.Failed;
        }

        if (permissions == PermissionMatrixOutcome.Failed)
            Report("info", Loc.T("DesignPreparationService.PermissionFailed"));
        else if (design == UxDesignOutcome.Designed || permissions != PermissionMatrixOutcome.Unchanged)
            Report("observation", Loc.T("DesignPreparationService.Done"));

        // Vai không có quyền riêng nào thì tài liệu và bản demo cũng không chỗ nào kêu — nói ra ở đây.
        var idle = PermissionMatrixBuilder.RolesWithoutOwnPermission(project.PermissionMatrix);
        if (idle.Count > 0)
            Report("info", Loc.T("DesignPreparationService.RolesWithoutOwnPermission", string.Join(", ", idle.Select(role => $"«{role}»"))));

        return null;
    }
}
