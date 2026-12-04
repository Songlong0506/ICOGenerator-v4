using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ICOGenerator.Migrations
{
    /// <inheritdoc />
    public partial class ThemNhipStreamChoCallLog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "FirstByteMs",
                table: "AgentModelCallLogs",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "MaxStreamGapMs",
                table: "AgentModelCallLogs",
                type: "bigint",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FirstByteMs",
                table: "AgentModelCallLogs");

            migrationBuilder.DropColumn(
                name: "MaxStreamGapMs",
                table: "AgentModelCallLogs");
        }
    }
}
