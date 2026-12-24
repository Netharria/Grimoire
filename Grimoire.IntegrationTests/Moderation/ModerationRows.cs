// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Lock;
using Grimoire.Features.Moderation.Mute;
using Grimoire.Functional.Data;
using Grimoire.Functional.Effects;
using Grimoire.IntegrationTests.Database.Dapper;
using LanguageExt;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary>
///     Test reads of the moderation tables, for what no production statement reads back: whole tables, counts, and
///     columns as stored.
/// </summary>
internal static class ModerationRows
{
    private const string MuteColumns = """
        "SinId", "GuildId", "UserId", "MuteRoleId", "ModeratorId", "SetAt", "EndTime", "State", "ActivatedAt",
        "EndedAt", "RemovedBy", "RemoveReason", "Attempts", "NextAttemptAt", "LastFailure"
        """;

    private const string LockColumns = """
        "GuildId", "ChannelId", "SetAt", "Reason", "ModeratorId", "EndTime", "State", "ActivatedAt", "EndedAt",
        "RemovedBy", "RemoveReason", "Attempts", "NextAttemptAt", "LastFailure"
        """;

    /// <summary>Every mute, by when it was set.</summary>
    public static Sql Mutes =>
        Sql.Read(
            "Test.Mutes.All",
            $"""SELECT {MuteColumns} FROM "Settings"."Mutes" ORDER BY "SetAt", "SinId" """
        );

    /// <summary>Every channel lock, by when it was set.</summary>
    public static Sql ChannelLocks =>
        Sql.Read(
            "Test.ChannelLocks.All",
            $"""
            SELECT {LockColumns}, "PreviouslyAllowed", "PreviouslyDenied"
            FROM "Settings"."ChannelLocks" ORDER BY "SetAt"
            """
        );

    /// <summary>Every thread lock, by when it was set.</summary>
    public static Sql ThreadLocks =>
        Sql.Read(
            "Test.ThreadLocks.All",
            $"""SELECT {LockColumns} FROM "Settings"."ThreadLocks" ORDER BY "SetAt" """
        );

    /// <summary>Every sin as stored, by id.</summary>
    public static Sql Sins =>
        Sql.Read(
            "Test.Sins.All",
            """
            SELECT "Id", "SinType" AS "TypeNumber", "UserId", "GuildId", "ModeratorId", "SinOn"
            FROM "Sins" ORDER BY "Id"
            """
        );

    /// <summary>Every sin reason as stored, by sin and time.</summary>
    public static Sql SinReasons =>
        Sql.Read(
            "Test.SinReasonHistory.All",
            """
            SELECT "SinId", "Reason", "ModeratorId", "SetAt"
            FROM "SinReasonHistory" ORDER BY "SinId", "SetAt"
            """
        );

    /// <summary>Every pardon as stored, by sin.</summary>
    public static Sql Pardons =>
        Sql.Read(
            "Test.Pardons.All",
            """SELECT "SinId", "ModeratorId", "SetAt" FROM "Pardons" ORDER BY "SinId" """
        );

    /// <summary>Every pardon reason as stored, by sin and time.</summary>
    public static Sql PardonReasons =>
        Sql.Read(
            "Test.PardonReasonHistory.All",
            """
            SELECT "SinId", "Reason", "ModeratorId", "SetAt"
            FROM "PardonReasonHistory" ORDER BY "SinId", "SetAt"
            """
        );

    /// <summary>Every published post, by sin and type.</summary>
    public static Sql Published =>
        Sql.Read(
            "Test.PublishedMessages.All",
            """
            SELECT "SinId", "PublishType" AS "TypeNumber", "MessageId" FROM "PublishedMessages"
            ORDER BY "SinId", "PublishType"
            """
        );

    /// <summary>How many rows each moderation table holds.</summary>
    public static Sql Counts =>
        Sql.Read(
            "Test.Moderation.Counts",
            """
            SELECT (SELECT count(*) FROM "Sins") AS "Sins",
                   (SELECT count(*) FROM "SinReasonHistory") AS "SinReasons",
                   (SELECT count(*) FROM "Pardons") AS "Pardons",
                   (SELECT count(*) FROM "PardonReasonHistory") AS "PardonReasons",
                   (SELECT count(*) FROM "PublishedMessages") AS "Published",
                   (SELECT count(*) FROM "Settings"."Mutes") AS "Mutes"
            """
        );

    /// <summary>Sets who pardoned a sin first, and when.</summary>
    public static Sql SetFirstPardon(SinId sin, ModeratorId by, DateTimeOffset at) =>
        Sql.Write(
            "Test.Pardons.SetFirst",
            """
            UPDATE "Pardons" SET "ModeratorId" = @By, "SetAt" = @At WHERE "SinId" = @Sin
            """,
            new
            {
                Sin = sin,
                By = by,
                At = at,
            }
        );

    /// <summary>Every mute, as the domain reads it.</summary>
    public static async Task<Seq<Mute>> AllMutes(this DatabaseTestEnv rows) =>
        (await rows.MuteRows()).Map(row => row.ToMute());

    /// <summary>Every mute, as stored.</summary>
    public static Task<Seq<MuteSql.MuteRecord>> MuteRows(this DatabaseTestEnv rows) =>
        rows.Query<MuteSql.MuteRecord>(Mutes);

    /// <summary>
    ///     A mute recorded with the production statements, its sin and a Pending mute in one transaction, then made
    ///     Active at <paramref name="setAt" />, as an applied <c>/Mute</c> leaves it.
    /// </summary>
    public static async Task<Mute> SeedActiveMuteAsync(
        this DatabaseTestEnv rows,
        GuildId guild,
        UserId user,
        ModeratorId by,
        DateTimeOffset setAt,
        int minutes,
        RoleId role
    )
    {
        var moderator = new ModerationActor.Moderator(by);
        var mute = await rows.Succeed(
            Db<DatabaseRuntime>.Transaction(
                MuteSql.Record(
                    NewSin.Mute(moderator, user, guild, setAt, Option<ModerationReason>.None),
                    new MuteOrder(
                        guild,
                        user,
                        moderator,
                        setAt,
                        ModerationDuration.From(DurationType.Minutes, minutes).ShouldSucceed(),
                        role
                    ),
                    by
                )
            )
        );
        (await rows.Execute(MuteSql.Activate(mute.Sin, setAt))).ShouldBe(1);
        return mute;
    }

    /// <summary>Every channel lock, as the domain reads it.</summary>
    public static async Task<Seq<ChannelLock>> AllChannelLocks(this DatabaseTestEnv rows) =>
        (await rows.ChannelLockRows()).Map(row => row.ToLock());

    /// <summary>Every channel lock, as stored.</summary>
    public static Task<Seq<LockSql.ChannelLockRecord>> ChannelLockRows(this DatabaseTestEnv rows) =>
        rows.Query<LockSql.ChannelLockRecord>(ChannelLocks);

    /// <summary>Every thread lock, as stored.</summary>
    public static Task<Seq<LockSql.ThreadLockRecord>> ThreadLockRows(this DatabaseTestEnv rows) =>
        rows.Query<LockSql.ThreadLockRecord>(ThreadLocks);

    /// <summary>
    ///     A channel lock recorded with the production statements and made Active at <paramref name="setAt" />, as an
    ///     applied <c>/Lock</c> leaves it.
    /// </summary>
    public static async Task<ChannelLock> SeedActiveChannelLockAsync(
        this DatabaseTestEnv rows,
        GuildId guild,
        ChannelId channel,
        ModeratorId by,
        DateTimeOffset setAt,
        int minutes,
        ulong previouslyAllowed = 0
    )
    {
        var recorded = await rows.Succeed(
            Db<DatabaseRuntime>.Transaction(
                LockSql.RecordChannel(
                    new NewChannelLock(
                        Order(guild, channel, by, setAt, minutes),
                        new PreviouslyAllowedPermissions((long)previouslyAllowed),
                        new PreviouslyDeniedPermissions(0)
                    )
                )
            )
        );
        (await rows.Execute(LockSql.ActivateChannel(recorded, setAt))).ShouldBe(1);
        return recorded;
    }

    /// <summary>A thread lock recorded with the production statements, Active from its record.</summary>
    public static Task<ThreadLock> SeedThreadLockAsync(
        this DatabaseTestEnv rows,
        GuildId guild,
        ChannelId thread,
        ModeratorId by,
        DateTimeOffset setAt,
        int minutes
    ) =>
        rows.Succeed(
            Db<DatabaseRuntime>.Transaction(
                LockSql.RecordThread(new NewThreadLock(Order(guild, thread, by, setAt, minutes)))
            )
        );

    /// <summary>Moves the end of the channel's or thread's locks to <paramref name="endTime" />.</summary>
    public static Sql EndLocksAt(ChannelId channel, DateTimeOffset endTime) =>
        Sql.Write(
            "Test.Locks.EndAt",
            """
            UPDATE "Settings"."ChannelLocks" SET "EndTime" = @EndTime WHERE "ChannelId" = @Channel;
            UPDATE "Settings"."ThreadLocks" SET "EndTime" = @EndTime WHERE "ChannelId" = @Channel;
            """,
            new { Channel = channel, EndTime = endTime }
        );

    /// <summary>Moves every channel lock to <paramref name="guild" />.</summary>
    public static Sql MoveChannelLocks(GuildId guild) =>
        Sql.Write(
            "Test.ChannelLocks.Move",
            """
            UPDATE "Settings"."ChannelLocks" SET "GuildId" = @Guild
            """,
            new { Guild = guild }
        );

    private static LockOrder Order(
        GuildId guild,
        ChannelId channel,
        ModeratorId by,
        DateTimeOffset setAt,
        int minutes
    ) =>
        new(
            guild,
            channel,
            by,
            setAt,
            ModerationDuration.From(DurationType.Minutes, minutes).ShouldSucceed(),
            Option<ModerationReason>.None
        );

    /// <summary>Every thread lock, as the domain reads it.</summary>
    public static async Task<Seq<ThreadLock>> AllThreadLocks(this DatabaseTestEnv rows) =>
        (await rows.Query<LockSql.ThreadLockRecord>(ThreadLocks)).Map(row => row.ToLock());

    /// <summary>How many rows each moderation table holds.</summary>
    public static Task<TableCounts> CountsAsync(this DatabaseTestEnv rows) =>
        rows.Single<TableCounts>(Counts);

    /// <summary>Every sin, each with its reasons oldest first, by id.</summary>
    public static async Task<Seq<RecordedSin>> SinsAsync(this DatabaseTestEnv rows)
    {
        var reasons = await rows.Query<StoredReason>(SinReasons);
        return (await rows.Query<StoredSin>(Sins)).Map(sin => new RecordedSin(
            sin.SinId,
            sin.Type,
            new UserId((ulong)sin.UserId),
            new GuildId((ulong)sin.GuildId),
            sin.Actor,
            sin.SinOn,
            reasons.Filter(reason => reason.SinId == sin.Id).Map(reason => reason.Reason)
        ));
    }

    /// <summary>The one sin; fails the test unless there is exactly one.</summary>
    public static async Task<RecordedSin> SingleSinAsync(this DatabaseTestEnv rows) =>
        (await rows.SinsAsync()).ShouldHaveSingleItem();

    /// <summary>Records a sin with the production statement and returns its id.</summary>
    public static Task<SinId> AddSinAsync(this DatabaseTestEnv rows, NewSin sin) =>
        rows.WriteReturning<SinId>(SinSql.Insert(sin));

    /// <summary>
    ///     Records a sin with the production statements, its first reason with it and each further one a minute apart,
    ///     so the last is the newest. A warn with no reason is written as a bare row.
    /// </summary>
    public static async Task<SeededSin> SeedSinAsync(
        this DatabaseTestEnv rows,
        SinType type,
        ModerationActor actor,
        UserId user,
        GuildId guild,
        DateTimeOffset at,
        params string[] reasons
    )
    {
        var first = Prelude.toSeq(reasons).Head.Map(Reason);
        var id =
            type == SinType.Warn && first.IsNone
                ? await rows.WriteReturning<SinId>(
                    Sql.Write(
                        "Test.Sins.AddWithoutReason",
                        """
                        INSERT INTO "Sins" ("UserId", "GuildId", "ModeratorId", "SinType", "SinOn")
                        VALUES (@User, @Guild, @Actor, @Type, @At)
                        RETURNING "Id"
                        """,
                        new
                        {
                            User = user,
                            Guild = guild,
                            Actor = ModeratorOf(actor),
                            Type = (int)type,
                            At = at,
                        }
                    )
                )
                : await rows.AddSinAsync(
                    type switch
                    {
                        SinType.Warn => NewSin.Warn(actor, user, guild, at, first.ShouldBeSome()),
                        SinType.Mute => NewSin.Mute(actor, user, guild, at, first),
                        SinType.Ban => NewSin.Ban(actor, user, guild, at, first),
                        SinType.Kick => NewSin.Kick(actor, user, guild, at, first),
                        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
                    }
                );
        foreach (var (reason, index) in reasons.Skip(1).Select((reason, index) => (reason, index)))
            (
                await rows.WriteReturning<bool>(
                    SinSql.AddReason(guild, id, actor, Reason(reason), at.AddMinutes(index + 1))
                )
            ).ShouldBeTrue();
        return new SeededSin(id, at);
    }

    /// <summary>
    ///     Pardons a sin with the production statement; with no reason, writes the pardon as a bare row.
    /// </summary>
    public static async Task SeedPardonAsync(
        this DatabaseTestEnv rows,
        GuildId guild,
        SinId sin,
        ModeratorId by,
        DateTimeOffset at,
        string? reason = null
    )
    {
        if (reason is null)
            (
                await rows.Execute(
                    Sql.Write(
                        "Test.Pardons.AddWithoutReason",
                        """
                        INSERT INTO "Pardons" ("SinId", "ModeratorId", "SetAt")
                        VALUES (@Sin, @By, @At)
                        """,
                        new
                        {
                            Sin = sin,
                            By = by,
                            At = at,
                        }
                    )
                )
            ).ShouldBe(1);
        else
            (
                await rows.WriteReturning<SinSql.PardonRow>(
                    SinSql.Pardon(guild, sin, by, Reason(reason), at)
                )
            ).Found.ShouldBeTrue();
    }

    private static ModerationReason Reason(string text) =>
        ModerationReason.Create(text).ShouldSucceed();

    private static long? ModeratorOf(ModerationActor actor) =>
        actor switch
        {
            ModerationActor.Moderator(var id) => (long)id.Value,
            ModerationActor.System => null,
        };

    private static ModerationActor ActorOf(long? moderator) =>
        moderator is { } id
            ? new ModerationActor.Moderator(new ModeratorId((ulong)id))
            : new ModerationActor.System();

    /// <summary>A seeded sin's id and when it was recorded.</summary>
    public sealed record SeededSin(SinId Id, DateTimeOffset SinOn);

    /// <summary>A sin with its reasons, oldest first.</summary>
    public sealed record RecordedSin(
        SinId Id,
        SinType SinType,
        UserId UserId,
        GuildId GuildId,
        ModerationActor Actor,
        DateTimeOffset SinOn,
        Seq<string> Reasons
    );

    /// <summary>A sin as stored: the type as its number, the system as no moderator.</summary>
    public sealed record StoredSin(
        long Id,
        int TypeNumber,
        long UserId,
        long GuildId,
        long? ModeratorId,
        DateTimeOffset SinOn
    )
    {
        public SinId SinId => new(this.Id);
        public SinType Type => (SinType)this.TypeNumber;
        public ModerationActor Actor => ActorOf(this.ModeratorId);
    }

    /// <summary>A sin's or a pardon's reason as stored.</summary>
    public sealed record StoredReason(
        long SinId,
        string Reason,
        long? ModeratorId,
        DateTimeOffset SetAt
    )
    {
        public ModerationActor Actor => ActorOf(this.ModeratorId);
    }

    /// <summary>A pardon as stored.</summary>
    public sealed record StoredPardon(long SinId, long ModeratorId, DateTimeOffset SetAt)
    {
        public ModeratorId Moderator => new((ulong)this.ModeratorId);
    }

    /// <summary>A published post as stored.</summary>
    public sealed record StoredPost(long SinId, int TypeNumber, MessageId MessageId)
    {
        public PublishType Type => (PublishType)this.TypeNumber;
    }

    /// <summary>The row counts of the moderation tables.</summary>
    public sealed record TableCounts(
        long Sins,
        long SinReasons,
        long Pardons,
        long PardonReasons,
        long Published,
        long Mutes
    );
}
