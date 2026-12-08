using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ICOGenerator.Migrations
{
    /// <inheritdoc />
    public partial class ThemDemLapLaiChoChecklistHocDuoc : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ConsolidatedAt",
                table: "AgentChecklistItems",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastSeenAt",
                table: "AgentChecklistItems",
                type: "datetime2",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<Guid>(
                name: "MergedIntoId",
                table: "AgentChecklistItems",
                type: "uniqueidentifier",
                nullable: true);

            // Mục có sẵn = mỗi mục được một dự án (dự án nguồn) chứng thực — đúng điều duy nhất ta biết về nó.
            migrationBuilder.AddColumn<int>(
                name: "ProjectCount",
                table: "AgentChecklistItems",
                type: "int",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.CreateTable(
                name: "AgentChecklistSightings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProjectId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SourceKind = table.Column<int>(type: "int", nullable: false),
                    Evidence = table.Column<string>(type: "nvarchar(600)", maxLength: 600, nullable: true),
                    SeenAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AgentChecklistSightings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AgentChecklistSightings_AgentChecklistItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "AgentChecklistItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AgentChecklistSightings_ItemId_ProjectId",
                table: "AgentChecklistSightings",
                columns: new[] { "ItemId", "ProjectId" },
                unique: true,
                filter: "[ProjectId] IS NOT NULL");

            // Lần gặp gần nhất của mục có sẵn = lúc nó được học (điểm phai tính từ đó, không phải từ năm 0001).
            migrationBuilder.Sql("UPDATE [AgentChecklistItems] SET [LastSeenAt] = [CreatedAt];");

            // Mỗi mục có sẵn được một lần gặp từ dự án nguồn của nó, để mục đó cùng một dạng với mục học sau
            // này: dự án nguồn gặp lại khoảng trống thì không bị đếm thêm một dự án nữa.
            migrationBuilder.Sql("""
                INSERT INTO [AgentChecklistSightings] ([Id], [ItemId], [ProjectId], [SourceKind], [Evidence], [SeenAt])
                SELECT NEWID(), [Id], [SourceProjectId], [SourceKind], [Evidence], [CreatedAt]
                FROM [AgentChecklistItems];
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AgentChecklistSightings");

            migrationBuilder.DropColumn(
                name: "ConsolidatedAt",
                table: "AgentChecklistItems");

            migrationBuilder.DropColumn(
                name: "LastSeenAt",
                table: "AgentChecklistItems");

            migrationBuilder.DropColumn(
                name: "MergedIntoId",
                table: "AgentChecklistItems");

            migrationBuilder.DropColumn(
                name: "ProjectCount",
                table: "AgentChecklistItems");
        }
    }
}
