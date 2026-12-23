using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Grimoire.Migrations
{
    /// <inheritdoc />
    public partial class CustomCommandsCaseAndUses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder
                .AlterDatabase()
                .OldAnnotation("Npgsql:PostgresExtension:fuzzystrmatch", ",,");

            migrationBuilder.AddColumn<int>(
                name: "Uses",
                table: "CustomCommandUsages",
                type: "integer",
                nullable: false,
                defaultValue: 1
            );

            migrationBuilder.AlterColumn<string>(
                name: "Content",
                table: "CustomCommands",
                type: "character varying(4000)",
                maxLength: 4000,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(2000)",
                oldMaxLength: 2000
            );

            migrationBuilder.AddCheckConstraint(
                name: "CK_CustomCommandUsages_Uses",
                table: "CustomCommandUsages",
                sql: "\"Uses\" > 0"
            );

            migrationBuilder.Sql(LowercaseNames);
            migrationBuilder.Sql("DROP EXTENSION IF EXISTS fuzzystrmatch;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_CustomCommandUsages_Uses",
                table: "CustomCommandUsages"
            );

            migrationBuilder.DropColumn(name: "Uses", table: "CustomCommandUsages");

            migrationBuilder
                .AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:fuzzystrmatch", ",,");
            migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS fuzzystrmatch;");

            migrationBuilder.AlterColumn<string>(
                name: "Content",
                table: "CustomCommands",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(4000)",
                oldMaxLength: 4000
            );
        }

        /// <summary>
        ///     Lowercases every custom command name, in its versions, their roles and its uses. Fails, changing nothing,
        ///     when two names in one server differ only in case.
        /// </summary>
        public const string LowercaseNames = """
            DO $$
            DECLARE collisions integer;
            BEGIN
                SELECT count(*) INTO collisions
                FROM (SELECT "GuildId", lower("Name")
                      FROM "CustomCommands"
                      GROUP BY 1, 2
                      HAVING count(DISTINCT "Name") > 1) c;
                IF collisions > 0 THEN
                    RAISE EXCEPTION '% custom command name(s) differ only in case from another in the same server; '
                        'rename or forget one of each before migrating', collisions;
                END IF;
            END $$;

            ALTER TABLE "CustomCommandsRole" DROP CONSTRAINT "FK_CustomCommandsRole_CustomCommands_Name_GuildId_CreatedAt";
            UPDATE "CustomCommands" SET "Name" = lower("Name") WHERE "Name" <> lower("Name");
            UPDATE "CustomCommandsRole" SET "Name" = lower("Name") WHERE "Name" <> lower("Name");
            UPDATE "CustomCommandUsages" SET "Name" = lower("Name") WHERE "Name" <> lower("Name");
            ALTER TABLE "CustomCommandsRole" ADD CONSTRAINT "FK_CustomCommandsRole_CustomCommands_Name_GuildId_CreatedAt"
                FOREIGN KEY ("Name", "GuildId", "CreatedAt") REFERENCES "CustomCommands" ("Name", "GuildId", "CreatedAt")
                ON DELETE CASCADE;
            """;
    }
}
