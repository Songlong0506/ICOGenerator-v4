using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ICOGenerator.Migrations
{
    /// <inheritdoc />
    /// <summary>
    /// Chỉ đổi dữ liệu: role IS4 dựng sẵn đổi từ HCP_CBO_API.CBO.* sang HCP_IDEAAPP_API.ITA.* (ADMIN, DEV,
    /// NORMALUSER). Quyền đã cấu hình dưới tên cũ được gộp sang tên mới (bỏ qua cặp đã có để không đụng unique
    /// (Role, Permission)), rồi xoá dòng tên cũ — không thì Admin mất hết quyền trừ ô khóa và dòng cũ bị coi là
    /// role đã mất bên IS4.
    /// </summary>
    public partial class DoiTenRoleSangHcpIdeaApp : Migration
    {
        private static readonly (string Old, string New)[] Renames =
        {
            ("HCP_CBO_API.CBO.ADMIN", "HCP_IDEAAPP_API.ITA.ADMIN"),
            ("HCP_CBO_API.CBO.TEAMDEV", "HCP_IDEAAPP_API.ITA.DEV"),
            ("HCP_CBO_API.CBO.USER", "HCP_IDEAAPP_API.ITA.NORMALUSER"),
        };

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var (from, to) in Renames)
                MoveRole(migrationBuilder, from, to);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var (from, to) in Renames)
                MoveRole(migrationBuilder, to, from);
        }

        private static void MoveRole(MigrationBuilder migrationBuilder, string from, string to)
        {
            migrationBuilder.Sql($"""
                INSERT INTO [RolePermissions] ([Id], [Role], [Permission])
                SELECT NEWID(), N'{to}', o.[Permission]
                FROM [RolePermissions] o
                WHERE o.[Role] = N'{from}'
                  AND NOT EXISTS (SELECT 1 FROM [RolePermissions] n
                                  WHERE n.[Role] = N'{to}' AND n.[Permission] = o.[Permission]);
                DELETE FROM [RolePermissions] WHERE [Role] = N'{from}';
                """);
        }
    }
}
