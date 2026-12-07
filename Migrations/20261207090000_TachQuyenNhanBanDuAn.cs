using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ICOGenerator.Migrations
{
    /// <inheritdoc />
    /// <summary>
    /// Tách quyền <c>ProjectsClone</c> (nhân bản dự án) khỏi <c>ProjectsCreate</c> để popup Permissions bật/tắt
    /// riêng được. Không đổi schema. Trước đây Clone đi theo <c>ProjectsCreate</c>, nên để hành vi ở hệ thống
    /// ĐANG CHẠY không đổi, migration cấp <c>ProjectsClone</c> cho MỌI role đang có <c>ProjectsCreate</c>. Hệ
    /// thống mới (bảng trống) thì seed <c>DbInitializer</c> cấp toàn bộ catalog cho Admin như mọi quyền khác.
    /// </summary>
    public partial class TachQuyenNhanBanDuAn : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "INSERT INTO RolePermissions (Id, Role, Permission) " +
                "SELECT NEWID(), rp.Role, 'ProjectsClone' FROM RolePermissions rp " +
                "WHERE rp.Permission = 'ProjectsCreate' " +
                "AND NOT EXISTS (SELECT 1 FROM RolePermissions x WHERE x.Role = rp.Role AND x.Permission = 'ProjectsClone');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Phải xoá MỌI dòng của quyền này: đọc lại tên enum không còn tồn tại là ném lỗi khi nạp quyền.
            migrationBuilder.Sql("DELETE FROM RolePermissions WHERE Permission = 'ProjectsClone';");
        }
    }
}
