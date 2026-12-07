using System.ComponentModel;

namespace ICOGenerator.Domain.Enums;

/// <summary>
/// Danh mục quyền ở mức HÀNH ĐỘNG cho từng màn hình. Lưu xuống DB dạng chuỗi (tên enum) trong
/// bảng RolePermission, nên ĐỪNG đổi tên các giá trị đã seed (sẽ làm "mồ côi" quyền cũ).
/// PermissionCatalog gom các quyền này theo màn hình để render ma trận cấu hình và lọc menu.
/// </summary>
public enum AppPermission
{
    [Description("Read")]
    ProjectsView,
    [Description("Create")]
    ProjectsCreate,
    // Nhân bản dự án — tách khỏi ProjectsCreate để cấp/thu riêng (tạo mới mà không nhân bản, hoặc ngược lại).
    [Description("Clone")]
    ProjectsClone,
    [Description("Update (name, description, org unit)")]
    ProjectsEdit,
    [Description("View all projects (not just own)")]
    ProjectsViewAll,
    [Description("Show Mockup button on project list")]
    ProjectsOpenMockup,
    [Description("Try other models for the Developer agent on POC Review (consumes real tokens)")]
    PocModelExperiment,

    [Description("Read")]
    RequirementsView,
    [Description("Manage requirements workflow (chat BA, approve, re-run...)")]
    RequirementsManage,
    // Nút «Xem bảng phân quyền» trên trang Requirements + hai endpoint của popup đó (đọc/lưu). Xếp chồng với
    // RequirementsManage (AND): có quyền này mà không quản lý được workflow thì vẫn không mở được popup.
    [Description("Show permission matrix button (view & edit the drafted matrix)")]
    RequirementsPermissionMatrix,

    [Description("Read")]
    AgentsView,
    [Description("Update")]
    AgentsManage,
    [Description("Approve & advance delivery steps (Architecture, code, test...)")]
    DeliveryAdvance,

    [Description("Read")]
    ModelsView,
    [Description("Create")]
    ModelsCreate,
    [Description("Update")]
    ModelsEdit,
    [Description("Delete")]
    ModelsDelete,

    [Description("Read")]
    UsageView,

    [Description("Read")]
    QualityView,

    [Description("Read")]
    EvalView,
    [Description("Manage scenarios & run evals (consumes real tokens)")]
    EvalManage,

    [Description("Read")]
    SettingsView,
    [Description("Update")]
    SettingsManage,

    [Description("Submit & view own feedback")]
    FeedbackView,
    [Description("View all feedback & update status (triage)")]
    FeedbackManage,

    [Description("Manage permission matrix")]
    AdministrationManageRoles,

    [Description("Read")]
    UserRolesView,
    [Description("Assign / revoke user roles (IdentityServer)")]
    UserRolesManage,

    [Description("Read Audit Log")]
    AuditView,

    [Description("Read System Logs")]
    SystemLogView
}
