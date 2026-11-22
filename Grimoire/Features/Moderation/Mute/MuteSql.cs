// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Data.Dapper;
using Grimoire.Features.Moderation.Sins;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Data;
using Grimoire.Settings.Domain;
using LanguageExt;

namespace Grimoire.Features.Moderation.Mute;

using Mute = Grimoire.Settings.Domain.Mute;

/// <summary>
///     The mute statements (spec 3.4, section 6.2). Pure: each builds a <see cref="Sql" /> value. Every transition
///     names the states it moves from, so it only moves forward (TD-1), and a lost race updates no row instead of
///     raising.
/// </summary>
public static class MuteSql
{
    public const string DueName = "Mutes.Due";
    public const string InForceName = "Mutes.InForce";
    public const string ActiveInGuildsName = "Mutes.ActiveInGuilds";
    public const string ReplaceInForceName = "Mutes.ReplaceInForce";
    public const string InsertPendingName = "Mutes.InsertPending";
    public const string ActivateName = "Mutes.Activate";
    public const string ExpireName = "Mutes.Expire";
    public const string RemoveName = "Mutes.Remove";
    public const string FailedName = "Mutes.Failed";
    public const string ParkName = "Mutes.Park";

    private const string Columns = """
        "SinId", "GuildId", "UserId", "MuteRoleId", "ModeratorId", "SetAt", "EndTime", "State", "ActivatedAt",
        "EndedAt", "RemovedBy", "RemoveReason", "Attempts", "NextAttemptAt", "LastFailure"
        """;

    /// <summary>
    ///     The processor's work: Pending mutes past their lease or retry time, and mutes in force past their end, in the
    ///     bot's guilds (MOD-6 step 2). IX_Mutes_EndTime's partial scan covers only what is in force.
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

    /// <summary>The member's mute in force, if any (IX_Mutes_InForce). <c>/Unmute</c> and the rejoin read it.</summary>
    public static Sql InForce(GuildId guild, UserId user) =>
        Sql.Read(InForceName, $"""
            SELECT {Columns}
            FROM "Settings"."Mutes"
            WHERE "GuildId" = @Guild AND "UserId" = @User AND "State" IN ('Pending', 'Active')
            """, new { Guild = guild, User = user });

    /// <summary>The startup check's mutes (spec 3.4, section 2.5): Active, with the end still ahead.</summary>
    public static Sql ActiveInGuilds(Seq<GuildId> guilds, DateTimeOffset now) =>
        Sql.Read(ActiveInGuildsName, $"""
            SELECT {Columns}
            FROM "Settings"."Mutes"
            WHERE "State" = 'Active' AND "EndTime" > @Now AND "GuildId" = ANY(@Guilds)
            """, new { Now = now, Guilds = DatabaseColumns.Ids(guilds) });

    /// <summary>
    ///     Records the sin and a Pending mute in one transaction (spec 3.4, section 2.1): the sin first, for its id
    ///     (DD-4), then the member's mute in force is replaced, then the new one is inserted, leased to the command so
    ///     the processor leaves the first try to it. Never retried. Returns the new mute.
    /// </summary>
    public static Func<IDatabaseSession, IO<Mute>> Record(NewSin sin, MuteOrder order) =>
        session =>
            from id in session.QuerySingle<SinId>(SinSql.Insert(sin))
            from mute in NewMute.Create(order, id).ToFin().Match(Succ: IO.pure, Fail: IO.fail<NewMute>)
            from _ in session.Execute(ReplaceInForce(mute.Order))
            from __ in session.Execute(InsertPending(mute))
            select Recorded(mute);

    /// <summary>The member's mute in force is ended by the new one: Removed, by its moderator, at its time.</summary>
    public static Sql ReplaceInForce(MuteOrder order) =>
        Sql.Write(ReplaceInForceName, """
            UPDATE "Settings"."Mutes"
            SET "State" = 'Removed', "EndedAt" = @SetAt, "RemovedBy" = @SetBy, "NextAttemptAt" = NULL
            WHERE "GuildId" = @Guild AND "UserId" = @User AND "State" IN ('Pending', 'Active')
            """, new { order.Guild, order.User, order.SetAt, order.SetBy });

    /// <summary>The new mute, Pending, leased to the command for <see cref="OutboxSchedule.Lease" />.</summary>
    public static Sql InsertPending(NewMute mute) =>
        Sql.Write(InsertPendingName, """
            INSERT INTO "Settings"."Mutes"
                ("SinId", "GuildId", "UserId", "MuteRoleId", "ModeratorId", "SetAt", "EndTime", "State",
                 "NextAttemptAt")
            VALUES (@Sin, @Guild, @User, @Role, @SetBy, @SetAt, @EndTime, 'Pending', @LeasedUntil)
            """, new
        {
            Sin = mute.SinId,
            mute.Order.Guild,
            mute.Order.User,
            Role = mute.Order.MuteRole,
            mute.Order.SetBy,
            mute.Order.SetAt,
            mute.Order.EndTime,
            LeasedUntil = mute.Order.SetAt + OutboxSchedule.Lease
        });

    /// <summary>Pending → Active, with the retry state cleared. 0 rows: already Active, or ended meanwhile.</summary>
    public static Sql Activate(SinId sin, DateTimeOffset at) =>
        Sql.Write(ActivateName, """
            UPDATE "Settings"."Mutes"
            SET "State" = 'Active', "ActivatedAt" = @At, "Attempts" = 0, "NextAttemptAt" = NULL, "LastFailure" = NULL
            WHERE "SinId" = @Sin AND "State" = 'Pending'
            """, new { Sin = sin, At = at });

    /// <summary>
    ///     In force → Expired. <paramref name="gaveUp" /> is the failure when the expiry couldn't do its work (TD-4).
    ///     0 rows: removed meanwhile.
    /// </summary>
    public static Sql Expire(SinId sin, DateTimeOffset at, Option<ItemFailure> gaveUp) =>
        Sql.Write(ExpireName, """
            UPDATE "Settings"."Mutes"
            SET "State" = 'Expired', "EndedAt" = @At, "NextAttemptAt" = NULL, "LastFailure" = @GaveUp
            WHERE "SinId" = @Sin AND "State" IN ('Pending', 'Active')
            """, new { Sin = sin, At = at, GaveUp = gaveUp.Map(failure => failure.ToString()).OrNull() });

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
            """, new { Sin = mute.SinId, Next = next, Failure = failure.ToString(), State = mute.State.Name });

    /// <summary>An absent member's Pending mute waits; no try is used (TD-4).</summary>
    public static Sql Park(SinId sin, DateTimeOffset next) =>
        Sql.Write(ParkName, """
            UPDATE "Settings"."Mutes" SET "NextAttemptAt" = @Next WHERE "SinId" = @Sin AND "State" = 'Pending'
            """, new { Sin = sin, Next = next });

    /// <summary>The mute as the insert left it: Pending, leased.</summary>
    private static Mute Recorded(NewMute mute) =>
        new(mute.Order.Guild, mute.Order.User, mute.SinId, mute.Order.MuteRole, mute.Order.SetBy, mute.Order.SetAt,
            mute.Order.EndTime, new ItemState.Pending())
        {
            Retry = OutboxRetry.None with { NextAttempt = mute.Order.SetAt + OutboxSchedule.Lease }
        };

    /// <summary>A row as Dapper reads it: ids as the stored <c>bigint</c>, states and failures as their names.</summary>
    public sealed record MuteRecord(
        long SinId,
        long GuildId,
        long UserId,
        long? MuteRoleId,
        long ModeratorId,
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
            new(new GuildId(unchecked((ulong)this.GuildId)), new UserId(unchecked((ulong)this.UserId)),
                new SinId(this.SinId),
                this.MuteRoleId is { } role ? new RoleId(unchecked((ulong)role)) : null,
                new ModeratorId(unchecked((ulong)this.ModeratorId)), this.SetAt, this.EndTime, this.ToState())
            {
                Retry = new OutboxRetry(this.Attempts, Optional(this.NextAttemptAt),
                    Optional(this.LastFailure).Map(Enum.Parse<ItemFailure>))
            };

        // The check constraint guarantees each state's fields.
        private ItemState ToState() => this.State switch
        {
            nameof(ItemState.Pending) => new ItemState.Pending(),
            nameof(ItemState.Active) => new ItemState.Active(Required(this.ActivatedAt)),
            nameof(ItemState.Expired) => new ItemState.Expired(Required(this.EndedAt)),
            nameof(ItemState.Removed) => new ItemState.Removed(Required(this.EndedAt),
                new ModeratorId(unchecked((ulong)Required(this.RemovedBy))), this.Reason),
            _ => throw new InvariantViolationException($"A stored mute has an unknown state, {this.State}.")
        };

        // Stored by a check that already passed, so a failure here can't happen; it reads as no reason.
        private ModerationReason? Reason =>
            ModerationReason.CreateIfNotBlank(this.RemoveReason).ToFin()
                .Match(Succ: reason => reason.ToNullable(), Fail: _ => null);

        private static T Required<T>(T? value) where T : struct =>
            value ?? throw new InvariantViolationException("A stored mute is missing a field its state requires.");
    }
}
