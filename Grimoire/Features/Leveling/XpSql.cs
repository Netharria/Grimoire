// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Data.Dapper;
using Grimoire.Features.Leveling.Gain;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Data;
using LanguageExt;

namespace Grimoire.Features.Leveling;

/// <summary>The XP ledger's statements. Pure: each builds a <see cref="Sql" /> value.</summary>
public static class XpSql
{
    public const string EarnName = "Xp.Earn";
    public const string CompactionCandidatesName = "Xp.CompactionCandidates";
    public const string TotalsName = "Xp.Totals";
    public const string FoldName = "Xp.Fold";

    /// <summary>
    ///     Records the earned entry unless the member has an earned entry after <paramref name="cooledSince" /> (the
    ///     stored cooldown) or one at the same time, and returns the member's total before it. Run it with
    ///     <c>Db.WriteReturning</c>.
    /// </summary>
    public static Sql Earn(XpEntry.Earned entry, DateTimeOffset cooledSince) =>
        Sql.Write(EarnName, """
                            WITH total AS (
                                SELECT coalesce(sum("Xp"), 0)::bigint AS before
                                FROM "XpHistory"
                                WHERE "UserId" = @User AND "GuildId" = @Guild),
                            earned AS (
                                INSERT INTO "XpHistory" ("UserId", "GuildId", "At", "Type", "Xp")
                                SELECT @User, @Guild, @At, @Type, @Xp
                                WHERE NOT EXISTS (SELECT 1 FROM "XpHistory"
                                                  WHERE "UserId" = @User AND "GuildId" = @Guild
                                                    AND "Type" = @Type AND "At" > @CooledSince)
                                ON CONFLICT DO NOTHING
                                RETURNING 1)
                            SELECT total.before AS "Before", EXISTS (SELECT 1 FROM earned) AS "Earned"
                            FROM total
                            """, new
        {
            entry.Guild,
            entry.User,
            At = GuildIssueSql.ToMicroseconds(entry.At),
            entry.Row.Type,
            entry.Row.Xp,
            CooledSince = GuildIssueSql.ToMicroseconds(cooledSince)
        });

    /// <summary>
    ///     Up to <paramref name="batch" /> members with two or more earned or compacted entries before
    ///     <paramref name="cutoff" />, in id order.
    /// </summary>
    public static Sql CompactionCandidates(DateTimeOffset cutoff, int batch) =>
        Sql.Read(CompactionCandidatesName, """
                                           SELECT "GuildId" AS "Guild", "UserId" AS "User"
                                           FROM "XpHistory"
                                           WHERE "Type" IN (@Earned, @Compacted) AND "At" < @Cutoff
                                           GROUP BY "GuildId", "UserId"
                                           HAVING count(*) > 1
                                           ORDER BY "GuildId", "UserId"
                                           LIMIT @Batch
                                           """, new
        {
            Earned = XpEntry.Earned.Type, Compacted = XpEntry.EarnedCompacted.Type, Cutoff = cutoff, Batch = batch
        });

    /// <summary>Each member's whole total, over every entry of every type. A member with no entries isn't returned.</summary>
    public static Sql Totals(Seq<XpMember> members) =>
        Sql.Read(TotalsName, """
                             SELECT x."GuildId" AS "Guild", x."UserId" AS "User", sum(x."Xp")::bigint AS "Total"
                             FROM unnest(@Guilds::bigint[], @Users::bigint[]) AS m("GuildId", "UserId")
                             JOIN "XpHistory" x ON x."GuildId" = m."GuildId" AND x."UserId" = m."UserId"
                             GROUP BY x."GuildId", x."UserId"
                             """, MemberArrays(members));

    /// <summary>
    ///     Replaces each member's earned and compacted entries before <paramref name="cutoff" /> with one compacted
    ///     entry holding their sum, at the newest one's time. Returns how many members and rows it folded: run it with
    ///     <c>WriteReturning</c>.
    /// </summary>
    public static Sql Fold(Seq<XpMember> members, DateTimeOffset cutoff) =>
        Sql.Write(FoldName, """
                            WITH folded AS (
                                DELETE FROM "XpHistory" x
                                USING unnest(@Guilds::bigint[], @Users::bigint[]) AS m("GuildId", "UserId")
                                WHERE x."GuildId" = m."GuildId" AND x."UserId" = m."UserId"
                                  AND x."Type" IN (@Earned, @Compacted) AND x."At" < @Cutoff
                                RETURNING x."GuildId", x."UserId", x."At", x."Xp"),
                            inserted AS (
                                INSERT INTO "XpHistory" ("GuildId", "UserId", "At", "Type", "Xp")
                                SELECT "GuildId", "UserId", max("At"), @Compacted, sum("Xp")
                                FROM folded
                                GROUP BY "GuildId", "UserId"
                                RETURNING 1)
                            SELECT (SELECT count(*) FROM inserted)::int AS "Members",
                                   (SELECT count(*) FROM folded)::int AS "Rows"
                            """, new
        {
            Guilds = DatabaseColumns.Ids(members.Map(member => member.Guild)),
            Users = DatabaseColumns.Ids(members.Map(member => member.User)),
            Earned = XpEntry.Earned.Type,
            Compacted = XpEntry.EarnedCompacted.Type,
            Cutoff = cutoff
        });

    private static object MemberArrays(Seq<XpMember> members) => new
    {
        Guilds = DatabaseColumns.Ids(members.Map(member => member.Guild)),
        Users = DatabaseColumns.Ids(members.Map(member => member.User))
    };

    /// <summary>What <see cref="Earn" /> returns: the total before, and whether the entry was written.</summary>
    public sealed record Earning(long Before, bool Earned);

    /// <summary>A member <see cref="CompactionCandidates" /> returns.</summary>
    public sealed record Candidate(GuildId Guild, UserId User)
    {
        public XpMember Member => new(Guild, User);
    }

    /// <summary>A member's total, as <see cref="Totals" /> returns it.</summary>
    public sealed record MemberTotal(GuildId Guild, UserId User, long Total)
    {
        public XpMember Member => new(Guild, User);
    }

    /// <summary>What <see cref="Fold" /> returns.</summary>
    public sealed record Folded(int Members, int Rows);
}
