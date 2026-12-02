using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ICOGenerator.Migrations
{
    /// <inheritdoc />
    /// <summary>
    /// Bỏ cấu hình structured output theo model: LlmClient luôn mở đầu ở json_schema và tự hạ mức khi endpoint
    /// từ chối (xem ResponseFormatLevels), nên cột này không còn ai đọc.
    /// </summary>
    public partial class XoaCotStructuredOutputMode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "StructuredOutputMode",
                table: "AiModels");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "StructuredOutputMode",
                table: "AiModels",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "None");
        }
    }
}
