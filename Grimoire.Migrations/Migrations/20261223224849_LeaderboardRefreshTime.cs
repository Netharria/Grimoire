using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Grimoire.Migrations;

/// <inheritdoc />
public partial class LeaderboardRefreshTime : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "LeaderboardRefresh",
            columns: table => new
            {
                Id = table.Column<bool>(type: "boolean", nullable: false),
                RefreshedAt = table.Column<DateTimeOffset>(
                    type: "timestamp with time zone",
                    nullable: false
                ),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_LeaderboardRefresh", x => x.Id);
                table.CheckConstraint("CK_LeaderboardRefresh_One", "\"Id\"");
            }
        );

        migrationBuilder.Sql("DROP MATERIALIZED VIEW leaderboard_view;");
        migrationBuilder.Sql(CreateLeaderboardView);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP MATERIALIZED VIEW leaderboard_view;");
        migrationBuilder.Sql(LeaderboardViewWithoutNames.CreateLeaderboardView);

        migrationBuilder.DropTable(name: "LeaderboardRefresh");
    }

    /// <summary>
    ///     The leaderboard view, ranks only, and its two unique indexes. The time of the refresh that computed them is
    ///     in <c>LeaderboardRefresh</c>.
    /// </summary>
    public const string CreateLeaderboardView = """
        CREATE MATERIALIZED VIEW leaderboard_view AS
        SELECT x."GuildId", x."UserId", x."TotalXp",
               ROW_NUMBER() OVER (PARTITION BY x."GuildId" ORDER BY x."TotalXp" DESC, x."UserId") AS "Rank"
        FROM (SELECT "GuildId", "UserId", sum("Xp") AS "TotalXp"
              FROM "XpHistory" GROUP BY "GuildId", "UserId" HAVING sum("Xp") > 0) x;

        CREATE UNIQUE INDEX idx_leaderboard_view_guild_user ON leaderboard_view ("GuildId", "UserId");
        CREATE UNIQUE INDEX idx_leaderboard_view_guild_rank ON leaderboard_view ("GuildId", "Rank");
        """;
}
