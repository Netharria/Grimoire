// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Data;
using LanguageExt;

namespace Grimoire.Features.Leveling.Leaderboard;

/// <summary>The leaderboard's statements, over the ranked view. Pure: each builds a <see cref="Sql" /> value.</summary>
public static class LeaderboardSql
{
    public const string FindName = "Leaderboard.Find";
    public const string PageName = "Leaderboard.Page";
    public const string RefreshName = "Leaderboard.Refresh";

    /// <summary>
    ///     How many members the guild ranks, <paramref name="user" />'s rank (<c>null</c> when they aren't ranked or none
    ///     is asked for), and when the ranks were computed (<c>null</c> when the guild ranks no one).
    /// </summary>
    public static Sql Find(GuildId guild, Option<UserId> user) =>
        Sql.Read(FindName, """
                           SELECT count(*)::bigint AS "Total",
                                  max("Rank") FILTER (WHERE "UserId" = @User)::bigint AS "Rank",
                                  max("RefreshedAt") AS "RefreshedAt"
                           FROM leaderboard_view
                           WHERE "GuildId" = @Guild
                           """, new { Guild = guild, User = user.Map(id => (UserId?)id).IfNone((UserId?)null) });

    /// <summary>
    ///     The guild's ranks <paramref name="first" /> to <paramref name="first" /> + <paramref name="count" /> − 1, in
    ///     order, each with the member's newest display name in this guild and newest username, read now.
    /// </summary>
    public static Sql Page(GuildId guild, long first, int count) =>
        Sql.Read(PageName, """
                           SELECT v."Rank", v."UserId" AS "User", v."TotalXp"::bigint AS "Xp",
                                  d."DisplayName", u."Username"
                           FROM leaderboard_view v
                           LEFT JOIN LATERAL (SELECT h."DisplayName" FROM "ServerDisplayNameHistory" h
                                              WHERE h."UserId" = v."UserId" AND h."GuildId" = v."GuildId"
                                              ORDER BY h."Timestamp" DESC LIMIT 1) d ON true
                           LEFT JOIN LATERAL (SELECT h."Username" FROM "UsernameHistory" h
                                              WHERE h."UserId" = v."UserId"
                                              ORDER BY h."Timestamp" DESC LIMIT 1) u ON true
                           WHERE v."GuildId" = @Guild AND v."Rank" >= @First AND v."Rank" < @First + @Count
                           ORDER BY v."Rank"
                           """, new { Guild = guild, First = first, Count = count });

    /// <summary>Recomputes the ranks from the ledger; readers keep the old ranks until it commits.</summary>
    public static Sql Refresh() =>
        Sql.Write(RefreshName, "REFRESH MATERIALIZED VIEW CONCURRENTLY leaderboard_view");

    /// <summary>What <see cref="Find" /> returns.</summary>
    public sealed record Position(long Total, long? Rank, DateTimeOffset? RefreshedAt);

    /// <summary>One row of <see cref="Page" />.</summary>
    public sealed record Row(long Rank, UserId User, long Xp, string? DisplayName, string? Username);
}
