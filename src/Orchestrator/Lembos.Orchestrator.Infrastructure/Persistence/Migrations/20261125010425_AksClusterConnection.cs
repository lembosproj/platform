using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Lembos.Orchestrator.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AksClusterConnection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AksClusterName",
                table: "ExecutionTargets",
                type: "character varying(63)",
                maxLength: 63,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AksResourceGroup",
                table: "ExecutionTargets",
                type: "character varying(90)",
                maxLength: 90,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AksClusterName",
                table: "ExecutionTargets");

            migrationBuilder.DropColumn(
                name: "AksResourceGroup",
                table: "ExecutionTargets");
        }
    }
}
