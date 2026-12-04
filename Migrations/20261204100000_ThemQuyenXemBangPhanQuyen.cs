using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ICOGenerator.Migrations
{
    /// <inheritdoc />
    /// <summary>
    /// Thêm quyền <c>RequirementsPermissionMatrix</c> — gác nút «Xem bảng phân quyền» trên trang Requirements và hai
    /// endpoint của popup đó. Không đổi schema. Seed <c>DbInitializer</c> chỉ chạy khi bảng RolePermissions còn trống,
    /// nên ở hệ thống ĐANG CHẠY migration tự cấp quyền mới cho Admin (role IS4 <c>HCP_IDEAAPP_API.ITA.ADMIN</c>).
    /// Role khác KHÔNG được cấp bù: đúng ý đồ là chỉ người được cấp quyền mới thấy nút — Admin cấp thêm ở popup
    /// Permissions (trang User Roles).
    /// </summary>
    public partial class ThemQuyenXemBangPhanQuyen : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "IF EXISTS (SELECT 1 FROM RolePermissions) " +
                "AND NOT EXISTS (SELECT 1 FROM RolePermissions WHERE Role = 'HCP_IDEAAPP_API.ITA.ADMIN' AND Permission = 'RequirementsPermissionMatrix') " +
                "INSERT INTO RolePermissions (Id, Role, Permission) VALUES (NEWID(), 'HCP_IDEAAPP_API.ITA.ADMIN', 'RequirementsPermissionMatrix');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Phải xoá MỌI dòng của quyền này: đọc lại tên enum không còn tồn tại là ném lỗi khi nạp quyền.
            migrationBuilder.Sql("DELETE FROM RolePermissions WHERE Permission = 'RequirementsPermissionMatrix';");
        }
    }
}
