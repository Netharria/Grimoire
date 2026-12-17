using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Grimoire.Migrations
{
    /// <inheritdoc />
    public partial class LevelRewardLog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                                 INSERT INTO "Settings"."GuildSettings" ("GuildId", "Document", "Version", "Value", "SetBy", "SetAt")
                                 SELECT s."GuildId", s."Document", s."Version" + 1,
                                        s."Value" || jsonb_build_object('RewardLogChannel', s."Value" -> 'LogChannel'),
                                        0, now()
                                 FROM (SELECT DISTINCT ON ("GuildId") "GuildId", "Document", "Version", "Value"
                                       FROM "Settings"."GuildSettings"
                                       WHERE "Document" = 'Leveling'
                                       ORDER BY "GuildId", "Version" DESC) s
                                 WHERE s."Value" ? 'LogChannel' AND NOT s."Value" ? 'RewardLogChannel';
                                 """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                                 UPDATE "Settings"."GuildSettings"
                                 SET "Value" = "Value" - 'RewardLogChannel'
                                 WHERE "Document" = 'Leveling';
                                 """);
        }
    }
}
