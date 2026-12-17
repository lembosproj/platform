using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Lembos.Orchestrator.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDocumentation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Documentation",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SubjectType = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceRepository = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    SourceRef = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    SourceFolder = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    SnapshotReadId = table.Column<Guid>(type: "uuid", nullable: true),
                    SnapshotCommit = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    SnapshotRepository = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    SnapshotRef = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    SnapshotFolder = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    SnapshotReadAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SnapshotFiles = table.Column<string>(type: "text", nullable: true),
                    FailureMessage = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    FailedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FailureRepository = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    FailureRef = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    FailureFolder = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    ReadRequestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReadId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReadStartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReadAskedUpTo = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: true),
                    LastModifiedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastModifiedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ConcurrencyToken = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Documentation", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Documentation_Principals_CreatedById",
                        column: x => x.CreatedById,
                        principalTable: "Principals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Documentation_Principals_LastModifiedById",
                        column: x => x.LastModifiedById,
                        principalTable: "Principals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Documentation_CreatedById",
                table: "Documentation",
                column: "CreatedById");

            migrationBuilder.CreateIndex(
                name: "IX_Documentation_LastModifiedById",
                table: "Documentation",
                column: "LastModifiedById");

            migrationBuilder.CreateIndex(
                name: "IX_Documentation_SubjectId_SubjectType",
                table: "Documentation",
                columns: new[] { "SubjectId", "SubjectType" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Documentation");
        }
    }
}
