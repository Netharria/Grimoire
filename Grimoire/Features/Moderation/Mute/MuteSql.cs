// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Data.Dapper;
using Grimoire.Features.Shared.MemberNames;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Data;
using Grimoire.Settings.Domain;
using LanguageExt;

namespace Grimoire.Features.Moderation.Mute;

using Mute = Domain.Mute;

/// <summary>
///     The mute statements. Pure: each builds a <see cref="Sql" /> value. Every transition names the states it moves
///     from: it only moves forward, and a lost race updates no row and raises nothing.
/// </summary>
public static class MuteSql
{
    public const string DueName = "Mutes.Due";
    public const string InForceName = "Mutes.InForce";
    public const string ActiveInGuildsName = "Mutes.ActiveInGuilds";
    public const string ReplaceInForceName = "Mutes.ReplaceInForce";
    public const string InsertPendingName = "Mutes.InsertPending";
    public const string InsertPendingUnlessInForceName = "Mutes.InsertPendingUnlessInForce";
    public const string ActivateName = "Mutes.Activate";
    public const string ExpireName = "Mutes.Expire";
    public const string RemoveName = "Mutes.Remove";
    public const string FailedName = "Mutes.Failed";
    public const string ParkName = "Mutes.Park";
    public const string StrandedGuildsName = "Mutes.StrandedGuilds";
    public const string ExpireStrandedName = "Mutes.ExpireStranded";
    public const string LatestUnliftedName = "Mutes.LatestUnlifted";
    public const string BotRemovedSinceName = "Mutes.BotRemovedSince";
    public const string InForceInName = "Mutes.InForceIn";

    private const string Columns = """
                                   "SinId", "GuildId", "UserId", "MuteRoleId", "ModeratorId", "SetAt", "EndTime", "State", "ActivatedAt",
                                   "EndedAt", "RemovedBy", "RemoveReason", "Attempts", "NextAttemptAt", "LastFailure"
                                   """;

    /// <summary>
    ///     The body's failure when a mute in force appeared between the read and the insert. Only the record raises it;
    ///     <c>MuteActions.RecordUnlessMuted</c> turns it into "already muted".
    /// </summary>
    public static readonly Error InForceMeanwhile = new Invalid("A mute came into force while this one was recorded.");

    /// <summary>
    ///     The processor's work: Pending mutes past their lease or retry time, and mutes in force past their end, in
    ///     the bot's guilds, by end time.
    /// </summary>
    public static Sql Due(DateTimeOffset now, Seq<GuildId> guilds, int limit) =>
        Sql.Read(DueName, $"""
                           SELECT {Columns}
                           FROM "Settings"."Mutes"
                           WHERE "State" IN ('Pending', 'Active')
                             AND ("State" = 'Pending' OR "EndTime" <= @Now)
                             AND ("NextAttemptAt" IS NULL OR "NextAttemptAt" <= @Now)
                             AND "GuildId" = ANY(@Guilds)
                           ORDER BY "EndTime"
                           LIMIT @Limit
                           """, new { Now = now, Guilds = DatabaseColumns.Ids(guilds), Limit = limit });

    /// <summary>The member's mute in force, if any. <c>/Unmute</c> and the rejoin read it.</summary>
    public static Sql InForce(GuildId guild, UserId user) =>
        Sql.Read(InForceName, $"""
                               SELECT {Columns}
                               FROM "Settings"."Mutes"
                               WHERE "GuildId" = @Guild AND "UserId" = @User AND "State" IN ('Pending', 'Active')
                               """, new { Guild = guild, User = user });

    /// <summary>
    ///     <c>/Mutes View</c>'s list: the guild's mutes in force whose end is still ahead, by end, each with the member's
    ///     newest display name in the guild and newest username.
    /// </summary>
    public static Sql InForceIn(GuildId guild, DateTimeOffset now) =>
        Sql.Read(InForceInName, $"""
                                 SELECT m."UserId" AS "User", m."EndTime" AS "EndsAt", m."State", {MemberNameSql.Columns}
                                 FROM "Settings"."Mutes" m
                                 {MemberNameSql.Joins("m.\"UserId\"", "m.\"GuildId\"")}
                                 WHERE m."GuildId" = @Guild AND m."State" IN ('Pending', 'Active') AND m."EndTime" > @Now
                                 ORDER BY m."EndTime", m."UserId"
                                 """, new { Guild = guild, Now = now });

    /// <summary>The startup check's mutes: Active, with the end still ahead.</summary>
    public static Sql ActiveInGuilds(Seq<GuildId> guilds, DateTimeOffset now) =>
        Sql.Read(ActiveInGuildsName, $"""
                                      SELECT {Columns}
                                      FROM "Settings"."Mutes"
                                      WHERE "State" = 'Active' AND "EndTime" > @Now AND "GuildId" = ANY(@Guilds)
                                      """, new { Now = now, Guilds = DatabaseColumns.Ids(guilds) });

    /// <summary>
    ///     Records the sin and a Pending mute in one transaction: the sin first, for its id, then the member's mute in
    ///     force is replaced, Removed by <paramref name="replacedBy" />, then the new one is inserted, leased to the
    ///     command so the processor leaves the first try to it. Never retried. Returns the new mute.
    /// </summary>
    public static Func<IDatabaseSession, IO<Mute>> Record(NewSin sin, MuteOrder order, ModeratorId replacedBy) =>
        session =>
            from id in session.QuerySingle<SinId>(SinSql.Insert(sin))
            from mute in NewMute.Create(order, id).ToFin().Match(IO.pure, IO.fail<NewMute>)
            from _ in session.Execute(ReplaceInForce(mute.Order, replacedBy))
            from __ in session.Execute(InsertPending(mute))
            select Recorded(mute);

    /// <summary>
    ///     The spam filter's record: the sin and a Pending mute, unless the member has a mute in force, which is never
    ///     replaced. It reads first: with a mute in force, nothing is written. A mute that comes into force between the
    ///     read and the insert fails the body with <see cref="InForceMeanwhile" />, which rolls the sin back. Never
    ///     retried.
    /// </summary>
    public static Func<IDatabaseSession, IO<MuteRecording>> RecordUnlessInForce(NewSin sin, MuteOrder order) =>
        session =>
            from inForce in session.Query<MuteRecord>(InForce(order.Guild, order.User))
            from recorded in inForce.Head.Match(
                found => IO.pure<MuteRecording>(new MuteRecording.AlreadyMuted(found.ToMute())),
                () =>
                    from id in session.QuerySingle<SinId>(SinSql.Insert(sin))
                    from mute in NewMute.Create(order, id).ToFin().Match(IO.pure, IO.fail<NewMute>)
                    from inserted in session.Execute(InsertPendingUnlessInForce(mute))
                    from _ in inserted == 1 ? IO.pure(unit) : IO.fail<Unit>(InForceMeanwhile)
                    select (MuteRecording)new MuteRecording.Recorded(Recorded(mute)))
            select recorded;

    /// <summary>The member's mute in force is ended by the new one: Removed, by its moderator, at its time.</summary>
    public static Sql ReplaceInForce(MuteOrder order, ModeratorId by) =>
        Sql.Write(ReplaceInForceName, """
                                      UPDATE "Settings"."Mutes"
                                      SET "State" = 'Removed', "EndedAt" = @SetAt, "RemovedBy" = @By, "NextAttemptAt" = NULL
                                      WHERE "GuildId" = @Guild AND "UserId" = @User AND "State" IN ('Pending', 'Active')
                                      """, new { order.Guild, order.User, order.SetAt, By = by });

    /// <summary>The new mute, Pending, leased to the command for <see cref="OutboxSchedule.Lease" />.</summary>
    public static Sql InsertPending(NewMute mute) =>
        Sql.Write(InsertPendingName, """
                                     INSERT INTO "Settings"."Mutes"
                                         ("SinId", "GuildId", "UserId", "MuteRoleId", "ModeratorId", "SetAt", "EndTime", "State",
                                          "NextAttemptAt")
                                     VALUES (@Sin, @Guild, @User, @Role, @SetBy, @SetAt, @EndTime, 'Pending', @LeasedUntil)
                                     """, PendingParameters(mute));

    /// <summary>
    ///     <see cref="InsertPending" />, unless a mute is in force: then no row. The conflict target is
    ///     <c>IX_Mutes_InForce</c>.
    /// </summary>
    public static Sql InsertPendingUnlessInForce(NewMute mute) =>
        Sql.Write(InsertPendingUnlessInForceName, """
                                                  INSERT INTO "Settings"."Mutes"
                                                      ("SinId", "GuildId", "UserId", "MuteRoleId", "ModeratorId", "SetAt", "EndTime", "State",
                                                       "NextAttemptAt")
                                                  VALUES (@Sin, @Guild, @User, @Role, @SetBy, @SetAt, @EndTime, 'Pending', @LeasedUntil)
                                                  ON CONFLICT ("GuildId", "UserId") WHERE "State" IN ('Pending', 'Active') DO NOTHING
                                                  """, PendingParameters(mute));

    private static object PendingParameters(NewMute mute) => new
    {
        Sin = mute.Sin,
        mute.Order.Guild,
        mute.Order.User,
        Role = mute.Order.MuteRole,
        SetBy = DatabaseColumns.ActorColumn(mute.Order.SetBy),
        mute.Order.SetAt,
        mute.Order.EndTime,
        LeasedUntil = mute.Order.SetAt + OutboxSchedule.Lease
    };

    /// <summary>Pending → Active, with the retry state cleared. 0 rows: already Active, or ended meanwhile.</summary>
    public static Sql Activate(SinId sin, DateTimeOffset at) =>
        Sql.Write(ActivateName, """
                                UPDATE "Settings"."Mutes"
                                SET "State" = 'Active', "ActivatedAt" = @At, "Attempts" = 0, "NextAttemptAt" = NULL, "LastFailure" = NULL
                                WHERE "SinId" = @Sin AND "State" = 'Pending'
                                """, new { Sin = sin, At = at });

    /// <summary>
    ///     In force → Expired. <paramref name="gaveUp" /> is the failure when the expiry couldn't do its work. 0 rows:
    ///     removed meanwhile.
    /// </summary>
    public static Sql Expire(SinId sin, DateTimeOffset at, Option<ItemFailure> gaveUp) =>
        Sql.Write(ExpireName, """
                              UPDATE "Settings"."Mutes"
                              SET "State" = 'Expired', "EndedAt" = @At, "NextAttemptAt" = NULL, "LastFailure" = @GaveUp
                              WHERE "SinId" = @Sin AND "State" IN ('Pending', 'Active')
                              """,
            new { Sin = sin, At = at, GaveUp = gaveUp.Map(failure => failure.ToString()).OrNull() });

    /// <summary><c>/Unmute</c>: in force → Removed. 0 rows: nothing in force any more, which counts as done.</summary>
    public static Sql Remove(GuildId guild, UserId user, ModeratorId by, DateTimeOffset at) =>
        Sql.Write(RemoveName, """
                              UPDATE "Settings"."Mutes"
                              SET "State" = 'Removed', "EndedAt" = @At, "RemovedBy" = @By, "NextAttemptAt" = NULL
                              WHERE "GuildId" = @Guild AND "UserId" = @User AND "State" IN ('Pending', 'Active')
                              """, new { Guild = guild, User = user, By = by, At = at });

    /// <summary>One try used, from the state it was read in. 0 rows: it moved on meanwhile.</summary>
    public static Sql Failed(Mute mute, DateTimeOffset next, ItemFailure failure) =>
        Sql.Write(FailedName, """
                              UPDATE "Settings"."Mutes"
                              SET "Attempts" = "Attempts" + 1, "NextAttemptAt" = @Next, "LastFailure" = @Failure
                              WHERE "SinId" = @Sin AND "State" = @State
                              """,
            new { Sin = mute.Sin, Next = next, Failure = failure.ToString(), State = ItemRecords.StateName(mute.State) });

    /// <summary>An absent member's Pending mute waits; no try is used.</summary>
    public static Sql Park(SinId sin, DateTimeOffset next) =>
        Sql.Write(ParkName, """
                            UPDATE "Settings"."Mutes" SET "NextAttemptAt" = @Next WHERE "SinId" = @Sin AND "State" = 'Pending'
                            """, new { Sin = sin, Next = next });

    /// <summary>The servers the bot isn't in that hold a mute in force past its end.</summary>
    public static Sql StrandedGuilds(Seq<GuildId> joined, DateTimeOffset now) =>
        Sql.Read(StrandedGuildsName, """
                                     SELECT DISTINCT "GuildId"
                                     FROM "Settings"."Mutes"
                                     WHERE "State" IN ('Pending', 'Active') AND "EndTime" <= @Now AND NOT ("GuildId" = ANY(@Joined))
                                     """, new { Now = now, Joined = DatabaseColumns.Ids(joined) });

    /// <summary>
    ///     The server's mutes in force past their end → Expired at their end, with <c>BotRemoved</c>: the role was never
    ///     taken off. Returns each expired mute's sin and member.
    /// </summary>
    public static Sql ExpireStranded(GuildId guild, DateTimeOffset now) =>
        Sql.Write(ExpireStrandedName, """
                                      UPDATE "Settings"."Mutes"
                                      SET "State" = 'Expired', "EndedAt" = "EndTime", "NextAttemptAt" = NULL, "LastFailure" = 'BotRemoved'
                                      WHERE "GuildId" = @Guild AND "State" IN ('Pending', 'Active') AND "EndTime" <= @Now
                                      RETURNING "SinId", "UserId", "EndTime"
                                      """, new { Guild = guild, Now = now });

    /// <summary>The member's newest mute, only when it expired while the bot was out of the server.</summary>
    public static Sql LatestUnlifted(GuildId guild, UserId user) =>
        Sql.Read(LatestUnliftedName, $"""
                                      SELECT {Columns}
                                      FROM (
                                          SELECT {Columns}
                                          FROM "Settings"."Mutes"
                                          WHERE "GuildId" = @Guild AND "UserId" = @User
                                          ORDER BY "SetAt" DESC
                                          LIMIT 1) AS latest
                                      WHERE "State" = 'Expired' AND "LastFailure" = 'BotRemoved'
                                      """, new { Guild = guild, User = user });

    /// <summary>The server's mutes that ended at or after <paramref name="since" /> while the bot was out of it.</summary>
    public static Sql BotRemovedSince(GuildId guild, DateTimeOffset since) =>
        Sql.Read(BotRemovedSinceName, """
                                      SELECT "SinId", "UserId", "EndTime"
                                      FROM "Settings"."Mutes"
                                      WHERE "GuildId" = @Guild AND "State" = 'Expired' AND "LastFailure" = 'BotRemoved' AND "EndedAt" >= @Since
                                      ORDER BY "EndTime", "SinId"
                                      """, new { Guild = guild, Since = since });

    /// <summary>The mute as the insert left it: Pending, leased.</summary>
    private static Mute Recorded(NewMute mute) =>
        new(mute.Order.Guild, mute.Order.User, mute.Sin, mute.Order.MuteRole, mute.Order.SetBy, mute.Order.SetAt,
            mute.Order.EndTime, new ItemState.Pending())
        {
            Retry = OutboxRetry.None with { NextAttempt = mute.Order.SetAt + OutboxSchedule.Lease }
        };

    /// <summary>A mute expired while the bot was out of its server.</summary>
    public sealed record StrandedMuteRecord(long SinId, long UserId, DateTimeOffset EndTime)
    {
        public UserId User => new(unchecked((ulong)UserId));
    }

    /// <summary>A row as Dapper reads it: ids as the stored <c>bigint</c>, states and failures as their names.</summary>
    /// <summary>One row of <see cref="InForceIn" />.</summary>
    public sealed record Listed(
        UserId User,
        DateTimeOffset EndsAt,
        string State,
        string? DisplayName,
        string? Username);

    public sealed record MuteRecord(
        long SinId,
        long GuildId,
        long UserId,
        long? MuteRoleId,
        long? ModeratorId,
        DateTimeOffset SetAt,
        DateTimeOffset EndTime,
        string State,
        DateTimeOffset? ActivatedAt,
        DateTimeOffset? EndedAt,
        long? RemovedBy,
        string? RemoveReason,
        int Attempts,
        DateTimeOffset? NextAttemptAt,
        string? LastFailure)
    {
        public Mute ToMute() =>
            new(new GuildId(unchecked((ulong)GuildId)), new UserId(unchecked((ulong)UserId)),
                new SinId(SinId),
                Optional(MuteRoleId).Map(role => new RoleId(unchecked((ulong)role))),
                DatabaseColumns.Actor(ModeratorId), SetAt, EndTime,
                ItemRecords.State(State, ActivatedAt, EndedAt, RemovedBy, RemoveReason,
                    "Mutes")) { Retry = ItemRecords.Retry(Attempts, NextAttemptAt, LastFailure) };
    }
}
