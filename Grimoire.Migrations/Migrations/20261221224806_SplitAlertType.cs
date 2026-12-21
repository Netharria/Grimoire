using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Grimoire.Migrations
{
    /// <inheritdoc />
    public partial class SplitAlertType : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Discriminator",
                table: "AlertOccurrences",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_AlertOccurrences_ReportedAt",
                table: "AlertOccurrences",
                column: "ReportedAt",
                filter: "\"ReportedAt\" IS NOT NULL");

            migrationBuilder.Sql("""
                                 UPDATE "AlertOccurrences"
                                 SET "Discriminator" = substring("AlertType" FROM '^[A-Za-z]+ \((.*)\)$'),
                                     "AlertType" = substring("AlertType" FROM '^([A-Za-z]+)')
                                 WHERE "AlertType" ~ '^[A-Za-z]+ \(.*\)$';
                                 """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                                 UPDATE "AlertOccurrences"
                                 SET "AlertType" = left("AlertType" || ' (' || "Discriminator" || ')', 100)
                                 WHERE "Discriminator" IS NOT NULL;
                                 """);

            migrationBuilder.DropIndex(
                name: "IX_AlertOccurrences_ReportedAt",
                table: "AlertOccurrences");

            migrationBuilder.DropColumn(
                name: "Discriminator",
                table: "AlertOccurrences");
        }
    }
}
