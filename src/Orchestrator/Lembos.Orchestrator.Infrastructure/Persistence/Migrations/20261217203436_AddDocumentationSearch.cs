using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Lembos.Orchestrator.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDocumentationSearch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DocumentationSections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DocumentationId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubjectType = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SubjectId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReadId = table.Column<Guid>(type: "uuid", nullable: false),
                    Path = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    PageTitle = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    Heading = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    Anchor = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    PageIndex = table.Column<int>(type: "integer", nullable: false),
                    Order = table.Column<int>(type: "integer", nullable: false),
                    IndexedText = table.Column<string>(type: "text", nullable: true),
                    Language = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentationSections", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DocumentationSections_Documentation_DocumentationId",
                        column: x => x.DocumentationId,
                        principalTable: "Documentation",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentationSections_DocumentationId",
                table: "DocumentationSections",
                column: "DocumentationId");

            // The full-text search column, which the model does not map, and the trigger that makes it as a row is
            // written: from the section's text, in the row's language, which a generated column could not read. The
            // trigger then empties the text, and the check refuses a row that keeps any, so the database holds the
            // words' stems and never the pages' text, which stays in the encrypted store (ADR021). A heading and its
            // page's title weigh more than the text.
            migrationBuilder.Sql("""
                ALTER TABLE "DocumentationSections" ADD COLUMN "Search" tsvector NOT NULL;

                CREATE FUNCTION documentation_sections_search() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    NEW."Search" :=
                        setweight(to_tsvector(NEW."Language"::regconfig, coalesce(NEW."Heading", '') || ' ' || NEW."PageTitle"), 'A')
                        || setweight(to_tsvector(NEW."Language"::regconfig, coalesce(NEW."IndexedText", '')), 'B');
                    NEW."IndexedText" := NULL;
                    RETURN NEW;
                END
                $$;

                CREATE TRIGGER "DocumentationSections_Search"
                    BEFORE INSERT ON "DocumentationSections"
                    FOR EACH ROW EXECUTE FUNCTION documentation_sections_search();

                ALTER TABLE "DocumentationSections"
                    ADD CONSTRAINT "CK_DocumentationSections_NoText" CHECK ("IndexedText" IS NULL);

                CREATE INDEX "IX_DocumentationSections_Search" ON "DocumentationSections" USING GIN ("Search");
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DocumentationSections");

            migrationBuilder.Sql("DROP FUNCTION documentation_sections_search();");
        }
    }
}
