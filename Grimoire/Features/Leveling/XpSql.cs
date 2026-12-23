// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Data.Dapper;
using Grimoire.Features.Leveling.Gain;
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
    public const string TotalName = "Xp.Total";
    public const string AwardName = "Xp.Award";
    public const string ReclaimLockName = "Xp.ReclaimLock";
    public const string ReclaimName = "Xp.Reclaim";

    /// <summary>The first key of the reclaim lock: the class of every member's reclaim lock.</summary>
    public const int ReclaimLockClass = 3_150;

    /// <summary>The entry's stored columns: its type, its signed amount and the moderator, if one did it.</summary>
    [Pure]
    public static (string Type, long Xp, ModeratorId? AwarderId) Columns(XpEntry entry) =>
        entry switch
        {
            XpEntry.Earned earned => (Types.Earned, earned.Amount.Value, null),
            XpEntry.Awarded awarded => (Types.Awarded, awarded.Amount.Value, awarded.By),
            XpEntry.Reclaimed reclaimed => (Types.Reclaimed, reclaimed.Amount.Value,
                reclaimed.By is ModerationActor.Moderator moderator ? moderator.Id : null),
            XpEntry.Migrated migrated => (Types.Migrated, migrated.Amount.Value, null),
            XpEntry.EarnedCompacted compacted => (Types.EarnedCompacted, compacted.Amount.Value, null)
        };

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
                            """,
            new
            {
                entry.Guild,
                entry.User,
                At = StoredTime.Of(entry.At),
                Columns(entry).Type,
                Columns(entry).Xp,
                CooledSince = StoredTime.Of(cooledSince)
            });

    /// <summary>The member's total over every entry; 0 with none. A negative legacy sum is returned as it is.</summary>
    public static Sql Total(GuildId guild, UserId user) =>
        Sql.Read(TotalName, """
                            SELECT coalesce(sum("Xp"), 0)::bigint
                            FROM "XpHistory"
                            WHERE "UserId" = @User AND "GuildId" = @Guild
                            """, new { Guild = guild, User = user });

    /// <summary>
    ///     Records the award unless the member already has an entry at the same time, and returns the member's total
    ///     before it. Run it with <c>Db.WriteReturning</c>.
    /// </summary>
    public static Sql Award(XpEntry.Awarded entry) =>
        Sql.Write(AwardName, """
                             WITH total AS (
                                 SELECT coalesce(sum("Xp"), 0)::bigint AS before
                                 FROM "XpHistory"
                                 WHERE "UserId" = @User AND "GuildId" = @Guild),
                             awarded AS (
                                 INSERT INTO "XpHistory" ("UserId", "GuildId", "At", "Type", "Xp", "AwarderId")
                                 VALUES (@User, @Guild, @At, @Type, @Xp, @AwarderId)
                                 ON CONFLICT DO NOTHING
                                 RETURNING 1)
                             SELECT total.before AS "Before", EXISTS (SELECT 1 FROM awarded) AS "Recorded"
                             FROM total
                             """,
            new
            {
                entry.Guild,
                entry.User,
                At = StoredTime.Of(entry.At),
                Columns(entry).Type,
                Columns(entry).Xp,
                Columns(entry).AwarderId
            });

    /// <summary>
    ///     The member's reclaim lock, held to the end of the transaction: two reclaims of one member run one after the
    ///     other. Run it first in the transaction of <see cref="Reclaim" />.
    /// </summary>
    public static Sql ReclaimLock(GuildId guild, UserId user) =>
        Sql.Write(ReclaimLockName, """
                                   SELECT pg_advisory_xact_lock(@Class, hashtext(@Guild::text || ':' || @User::text))
                                   """, new { Class = ReclaimLockClass, Guild = guild, User = user });

    /// <summary>
    ///     Takes <paramref name="amount" /> from the member, capped at their total (all of it with None), as a reclaimed
    ///     entry by <paramref name="by" />. Writes nothing when the total isn't above 0, or when the member has an
    ///     entry at the same time. Returns the amount taken, 0 for nothing. Run it inside the transaction, after
    ///     <see cref="ReclaimLock" />.
    /// </summary>
    public static Sql Reclaim(GuildId guild, UserId user, Option<PositiveXpAmount> amount, DateTimeOffset at,
        ModerationActor by) =>
        Sql.Write(ReclaimName, """
                               WITH total AS (
                                   SELECT coalesce(sum("Xp"), 0)::bigint AS total
                                   FROM "XpHistory"
                                   WHERE "UserId" = @User AND "GuildId" = @Guild),
                               taken AS (
                                   INSERT INTO "XpHistory" ("UserId", "GuildId", "At", "Type", "Xp", "AwarderId")
                                   SELECT @User, @Guild, @At, @Type, -least(total.total, coalesce(@Amount, total.total)),
                                          @AwarderId
                                   FROM total
                                   WHERE total.total > 0
                                   ON CONFLICT DO NOTHING
                                   RETURNING -"Xp" AS taken)
                               SELECT coalesce((SELECT taken FROM taken), 0)::bigint
                               """,
            new
            {
                Guild = guild,
                User = user,
                At = StoredTime.Of(at),
                Type = Types.Reclaimed,
                Amount = amount.Map(xp => (long?)xp.Value).IfNone((long?)null),
                AwarderId = DatabaseColumns.ActorColumn(by)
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
                                           """,
            new
                {
                    Earned = Types.Earned,
                    Compacted = Types.EarnedCompacted,
                    Cutoff = cutoff,
                    Batch = batch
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
                            """,
            new
            {
                Guilds = DatabaseColumns.Ids(members.Map(member => member.Guild)),
                Users = DatabaseColumns.Ids(members.Map(member => member.User)),
                Earned = Types.Earned,
                Compacted = Types.EarnedCompacted,
                Cutoff = cutoff
            });

    private static object MemberArrays(Seq<XpMember> members) => new
    {
        Guilds = DatabaseColumns.Ids(members.Map(member => member.Guild)),
        Users = DatabaseColumns.Ids(members.Map(member => member.User))
    };

    /// <summary>What <see cref="Earn" /> returns: the total before, and whether the entry was written.</summary>
    public sealed record Earning(long Before, bool Earned);

    /// <summary>What <see cref="Award" /> returns: the total before, and whether the entry was written.</summary>
    public sealed record Awarding(long Before, bool Recorded);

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

    /// <summary>The stored <c>Type</c> of each kind of entry.</summary>
    public static class Types
    {
        public const string Earned = "Earned";
        public const string Awarded = "Awarded";
        public const string Reclaimed = "Reclaimed";
        public const string Migrated = "Migrated";
        public const string EarnedCompacted = "EarnedCompacted";
    }
}
