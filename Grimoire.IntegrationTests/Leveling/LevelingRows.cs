// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Leveling;
using Grimoire.Features.Leveling.Leaderboard;
using Grimoire.Functional.Data;
using Grimoire.IntegrationTests.Database.Dapper;
using LanguageExt;

namespace Grimoire.IntegrationTests.Leveling;

/// <summary>
///     Test reads and seeds of the XP ledger: through the production statements where one reads or writes it, and as
///     stored where none does.
/// </summary>
internal static class LevelingRows
{
    /// <summary>Records earned XP with the production statement, ten minutes ago unless told when.</summary>
    public static async Task EarnAsync(
        this DatabaseTestEnv rows,
        GuildId guild,
        UserId user,
        int xp,
        DateTimeOffset? at = null
    )
    {
        var when = at ?? DateTimeOffset.UtcNow.AddMinutes(-10);
        (
            await rows.WriteReturning<XpSql.Earning>(
                XpSql.Earn(
                    new XpEntry.Earned(
                        guild,
                        user,
                        when,
                        PositiveXpAmount.Create(xp).ShouldSucceed()
                    ),
                    when
                )
            )
        ).Earned.ShouldBeTrue();
    }

    /// <summary>The member's total, as the bot reads it.</summary>
    public static Task<long> TotalAsync(this DatabaseTestEnv rows, GuildId guild, UserId user) =>
        rows.Single<long>(XpSql.Total(guild, user));

    /// <summary>The guild's ledger entries, oldest first, of every member or one, of every type or one.</summary>
    public static Task<Seq<StoredXp>> EntriesAsync(
        this DatabaseTestEnv rows,
        GuildId guild,
        UserId? user = null,
        string? type = null
    ) =>
        rows.Query<StoredXp>(
            Sql.Read(
                "Test.XpHistory.Of",
                """
                SELECT "UserId", "Type", "Xp", "AwarderId", "At" FROM "XpHistory"
                WHERE "GuildId" = @Guild
                  AND (@User::bigint IS NULL OR "UserId" = @User)
                  AND (@Type::text IS NULL OR "Type" = @Type)
                ORDER BY "At", "UserId"
                """,
                new
                {
                    Guild = guild,
                    User = user is { } id ? unchecked((long)id.Value) : (long?)null,
                    Type = type,
                }
            )
        );

    /// <summary>Refreshes the leaderboard view with the production statement.</summary>
    public static Task RefreshLeaderboardAsync(this DatabaseTestEnv rows) =>
        rows.Execute(LeaderboardSql.Refresh());

    /// <summary>One ledger entry, as stored.</summary>
    public sealed record StoredXp(
        long UserId,
        string Type,
        long Xp,
        long? AwarderId,
        DateTimeOffset At
    )
    {
        public ModeratorId? Awarder =>
            this.AwarderId is { } id ? new ModeratorId(unchecked((ulong)id)) : null;
    }
}
