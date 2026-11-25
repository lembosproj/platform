using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Lembos.Orchestrator.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class GroupExecutionImports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Imports",
                table: "GroupExecutions",
                type: "text",
                nullable: false,
                defaultValueSql: "'[]'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Imports",
                table: "GroupExecutions");
        }
    }
}
