using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Lembos.Orchestrator.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddAuditActingAccount : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ActingAccountId",
                table: "AuditLog",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_AuditLog_ActingAccountId",
                table: "AuditLog",
                column: "ActingAccountId");

            migrationBuilder.AddForeignKey(
                name: "FK_AuditLog_Principals_ActingAccountId",
                table: "AuditLog",
                column: "ActingAccountId",
                principalTable: "Principals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_AuditLog_Principals_ActingAccountId",
                table: "AuditLog");

            migrationBuilder.DropIndex(
                name: "IX_AuditLog_ActingAccountId",
                table: "AuditLog");

            migrationBuilder.DropColumn(
                name: "ActingAccountId",
                table: "AuditLog");
        }
    }
}
