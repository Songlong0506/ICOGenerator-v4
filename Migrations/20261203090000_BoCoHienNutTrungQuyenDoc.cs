using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ICOGenerator.Migrations
{
    /// <inheritdoc />
    /// <summary>
    /// Bỏ hai cờ hiển thị nút trên danh sách project trùng với quyền Read của trang đích:
    /// <c>ProjectsOpenRequirements</c> (nút nay theo <c>RequirementsView</c>) và <c>ProjectsOpenAgentDashboard</c>
    /// (nút nay theo <c>AgentsView</c>) — đúng quyền gác RequirementsController / AgentDashboardController.
    /// Phải xoá các dòng cũ: cột Permission đọc qua HasConversion&lt;string&gt;, gặp tên enum không còn tồn
    /// tại là ném lỗi ngay khi nạp quyền. Không cấp bù gì: role có cờ cũ mà thiếu quyền Read vốn đã bị chặn
    /// khi bấm nút.
    /// </summary>
    public partial class BoCoHienNutTrungQuyenDoc : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "DELETE FROM RolePermissions WHERE Permission IN ('ProjectsOpenRequirements', 'ProjectsOpenAgentDashboard');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Dựng lại cờ cho mọi role đang có quyền Read tương ứng — đúng hành vi hiển thị nút sau migration.
            migrationBuilder.Sql(
                "INSERT INTO RolePermissions (Id, Role, Permission) " +
                "SELECT NEWID(), Role, 'ProjectsOpenRequirements' FROM RolePermissions WHERE Permission = 'RequirementsView';");
            migrationBuilder.Sql(
                "INSERT INTO RolePermissions (Id, Role, Permission) " +
                "SELECT NEWID(), Role, 'ProjectsOpenAgentDashboard' FROM RolePermissions WHERE Permission = 'AgentsView';");
        }
    }
}
