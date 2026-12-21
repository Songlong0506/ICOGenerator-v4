using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ICOGenerator.Migrations
{
    /// <inheritdoc />
    public partial class CallLogAndConversationIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AgentModelCallLogs_CreatedAt",
                table: "AgentModelCallLogs");

            migrationBuilder.DropIndex(
                name: "IX_AgentModelCallLogs_ProjectId_AgentId_CreatedAt",
                table: "AgentModelCallLogs");

            migrationBuilder.DropIndex(
                name: "IX_AgentConversations_ProjectId",
                table: "AgentConversations");

            migrationBuilder.CreateIndex(
                name: "IX_AgentModelCallLogs_CreatedAt",
                table: "AgentModelCallLogs",
                column: "CreatedAt")
                .Annotation("SqlServer:Include", new[] { "ProjectId", "ModelId", "Endpoint", "PromptTokens", "CachedPromptTokens", "CompletionTokens", "IsSuccess" });

            migrationBuilder.CreateIndex(
                name: "IX_AgentModelCallLogs_ProjectId_AgentId_CreatedAt",
                table: "AgentModelCallLogs",
                columns: new[] { "ProjectId", "AgentId", "CreatedAt" })
                .Annotation("SqlServer:Include", new[] { "PromptTokens", "CachedPromptTokens", "CacheWritePromptTokens", "CompletionTokens", "TotalTokens" });

            migrationBuilder.CreateIndex(
                name: "IX_AgentConversations_ProjectId_ArchivedAt_CreatedAt",
                table: "AgentConversations",
                columns: new[] { "ProjectId", "ArchivedAt", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AgentModelCallLogs_CreatedAt",
                table: "AgentModelCallLogs");

            migrationBuilder.DropIndex(
                name: "IX_AgentModelCallLogs_ProjectId_AgentId_CreatedAt",
                table: "AgentModelCallLogs");

            migrationBuilder.DropIndex(
                name: "IX_AgentConversations_ProjectId_ArchivedAt_CreatedAt",
                table: "AgentConversations");

            migrationBuilder.CreateIndex(
                name: "IX_AgentModelCallLogs_CreatedAt",
                table: "AgentModelCallLogs",
                column: "CreatedAt")
                .Annotation("SqlServer:Include", new[] { "ProjectId", "ModelId", "PromptTokens", "CompletionTokens" });

            migrationBuilder.CreateIndex(
                name: "IX_AgentModelCallLogs_ProjectId_AgentId_CreatedAt",
                table: "AgentModelCallLogs",
                columns: new[] { "ProjectId", "AgentId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_AgentConversations_ProjectId",
                table: "AgentConversations",
                column: "ProjectId");
        }
    }
}
