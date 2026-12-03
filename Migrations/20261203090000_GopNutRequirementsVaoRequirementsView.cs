using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ICOGenerator.Migrations
{
    /// <inheritdoc />
    /// <summary>
    /// Bỏ quyền <c>ProjectsOpenRequirements</c> ("Show Requirements button on project list"): nút Requirements
    /// trên danh sách project nay đi theo <c>RequirementsView</c> — đúng quyền gác RequirementsController.
    /// Phải xoá các dòng cũ: cột Permission đọc qua HasConversion&lt;string&gt;, gặp tên enum không còn tồn
    /// tại là ném lỗi ngay khi nạp quyền. Không cấp bù gì: role có cờ cũ mà thiếu RequirementsView vốn đã bị
    /// chặn khi bấm nút.
    /// </summary>
    public partial class GopNutRequirementsVaoRequirementsView : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM RolePermissions WHERE Permission = 'ProjectsOpenRequirements';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Dựng lại cờ cho mọi role đang có RequirementsView — đúng hành vi hiển thị nút sau migration.
            migrationBuilder.Sql(
                "INSERT INTO RolePermissions (Id, Role, Permission) " +
                "SELECT NEWID(), Role, 'ProjectsOpenRequirements' FROM RolePermissions WHERE Permission = 'RequirementsView';");
        }
    }
}
