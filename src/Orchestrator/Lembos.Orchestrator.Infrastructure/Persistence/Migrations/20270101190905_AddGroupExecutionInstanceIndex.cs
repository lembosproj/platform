using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Lembos.Orchestrator.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddGroupExecutionInstanceIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_GroupExecutions_InstanceId_CreatedAt",
                table: "GroupExecutions",
                columns: new[] { "InstanceId", "CreatedAt" },
                descending: new[] { false, true });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_GroupExecutions_InstanceId_CreatedAt",
                table: "GroupExecutions");
        }
    }
}
