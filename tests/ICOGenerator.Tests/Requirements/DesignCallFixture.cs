using ICOGenerator.Contracts.Requirements;
using ICOGenerator.Data;
using ICOGenerator.Services.Prompts;
using ICOGenerator.Services.Llm;
using ICOGenerator.Services.Requirements;
using ICOGenerator.Services.Requirements.Maps;
using ICOGenerator.Services.Requirements.Ux;

namespace ICOGenerator.Tests.Requirements;

/// <summary>
/// Lời đáp tối thiểu cho các lời gọi THIẾT KẾ mà bước "Write Requirement" chạy trước khi soạn Brief
/// (<see cref="DesignPreparationService"/>): một luồng hai bước, một tác vụ, một màn hình đặt nó, một trường dữ
/// liệu, không bảng phân quyền nào. Dùng cho
/// các test của vòng soạn Brief — chúng kiểm phần Brief, không kiểm thiết kế (xem
/// <c>DesignPreparationServiceTests</c>), nhưng vòng soạn dừng hẳn khi không dựng được bản thiết kế.
/// </summary>
internal static class DesignCallFixture
{
    /// <summary>
    /// Lời đáp cho <paramref name="purpose"/> nếu đó là một lời gọi thiết kế; <c>false</c> khi không phải.
    /// </summary>
    public static bool TryAnswer(string purpose, out object? value)
    {
        switch (purpose)
        {
            case "BAFlowMapDraft":
                value = new FlowMapDraft
                {
                    Flows =
                    {
                        new FlowDraftRow
                        {
                            Name = "Gửi yêu cầu", Kind = FlowKind.Happy, Role = "Nhân viên",
                            Steps =
                            {
                                new FlowDraftStep { Actor = "Nhân viên", Action = "Gửi yêu cầu", Outcome = "Chờ duyệt" },
                                new FlowDraftStep { Actor = "Nhân viên", Action = "Xem trạng thái yêu cầu", Outcome = "" }
                            }
                        }
                    }
                };
                return true;
            case "BAUxInventory":
                value = new UxInventoryDraft
                {
                    Objects = { new UxObject { Name = "Request" } },
                    Tasks =
                    {
                        new UxTaskDraft { Name = "Gửi yêu cầu", Object = "Request", Kind = "create", Actors = { "Nhân viên" }, FlowSteps = { "Gửi yêu cầu", "Xem trạng thái yêu cầu" } }
                    }
                };
                return true;
            case "BAUxInventoryOrphans":
                value = new UxInventoryDraft();
                return true;
            case UxDataModelService.Purpose:
            case UxDataModelService.RevisionPurpose:
                value = DataModel("Request");
                return true;
            case "UiUxBlueprint":
            case "UiUxBlueprintRevision":
                value = new UxBlueprintDraft
                {
                    Screens =
                    {
                        new UxScreenDraft
                        {
                            Name = "Requests", Pattern = "list", Object = "Request", Audience = { "Nhân viên" },
                            Actions = { new UxAction { Task = "T-01", Label = "Gửi yêu cầu", Placement = "toolbar", Prominence = "primary" } }
                        }
                    },
                    Navigation =
                    {
                        new UxNavigation { Role = "Nhân viên", Landing = "Requests", Items = { new UxNavItem { Label = "Requests", Screen = "Requests" } } }
                    }
                };
                return true;
            case "BAPermissionMatrixDraft":
            case "BAPermissionMatrixPatch":
                value = new PermissionMatrixDraft();
                return true;
            default:
                value = null;
                return false;
        }
    }

    /// <summary>Lời đáp tối thiểu của lượt mô hình dữ liệu: mỗi đối tượng một trường nhập bắt buộc.</summary>
    public static UxDataModelDraft DataModel(params string[] objects)
    {
        var draft = new UxDataModelDraft();
        foreach (var name in objects)
            draft.Objects.Add(new UxObjectFieldsDraft
            {
                Object = name,
                Fields = { new UxFieldDraft { Name = "Title", Type = UxFieldType.Text, Required = true, MaxLength = 200 } }
            });
        return draft;
    }

    public static DesignPreparationService NewService(AppDbContext db, ILlmClient llm, PromptTemplateService prompts)
        => new(new FlowMapDraftService(db, llm, prompts), new ReportMapDraftService(db, llm, prompts), new UxDesignService(db, llm, prompts, new UxDataModelService(llm, prompts)), new PermissionMatrixDraftService(db, llm, prompts));
}
