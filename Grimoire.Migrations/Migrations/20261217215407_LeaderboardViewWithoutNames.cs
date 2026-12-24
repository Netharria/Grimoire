using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Grimoire.Migrations
{
    /// <inheritdoc />
    public partial class LeaderboardViewWithoutNames : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP MATERIALIZED VIEW leaderboard_view;");
            migrationBuilder.Sql(CreateLeaderboardView);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP MATERIALIZED VIEW leaderboard_view;");
            migrationBuilder.Sql(GrimoireSchema.CreateLeaderboardView);
        }

        /// <summary>
        ///     The leaderboard view, ranks only, with the time of the refresh that computed them, and its two unique
        ///     indexes.
        /// </summary>
        public const string CreateLeaderboardView = """
            CREATE MATERIALIZED VIEW leaderboard_view AS
            SELECT x."GuildId", x."UserId", x."TotalXp",
                   ROW_NUMBER() OVER (PARTITION BY x."GuildId" ORDER BY x."TotalXp" DESC, x."UserId") AS "Rank",
                   now() AS "RefreshedAt"
            FROM (SELECT "GuildId", "UserId", sum("Xp") AS "TotalXp"
                  FROM "XpHistory" GROUP BY "GuildId", "UserId" HAVING sum("Xp") > 0) x;

            CREATE UNIQUE INDEX idx_leaderboard_view_guild_user ON leaderboard_view ("GuildId", "UserId");
            CREATE UNIQUE INDEX idx_leaderboard_view_guild_rank ON leaderboard_view ("GuildId", "Rank");
            """;
    }
}
