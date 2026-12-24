// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Data.Dapper;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Data;
using LanguageExt;

namespace Grimoire.Features.Moderation.Lock;

/// <summary>
///     The channel and thread lock statements. Pure: each builds a <see cref="Sql" /> value. Every transition names the
///     states it moves from: it only moves forward, and a lost race updates no row and raises nothing. A lock's key is
///     its guild, channel and set time, so the single-row statements name all three, with the set time as stored (to
///     the microsecond).
/// </summary>
public static class LockSql
{
    /// <summary>
    ///     The processor's work, each row tagged with its kind: Pending channel locks past their lease or retry time and
    ///     channel locks in force past their end, then thread locks past their end, in the bot's guilds, each kind by
    ///     end time and at most <paramref name="limit" /> of it.
    /// </summary>
    public static Sql Due(DateTimeOffset now, Seq<GuildId> guilds, int limit) =>
        Sql.Read(
            DueName,
            $"""
            (SELECT 'Channel' AS "Kind", {ChannelColumns}
             FROM "Settings"."ChannelLocks"
             WHERE "State" IN ('Pending', 'Active')
               AND ("State" = 'Pending' OR "EndTime" <= @Now)
               AND ("NextAttemptAt" IS NULL OR "NextAttemptAt" <= @Now)
               AND "GuildId" = ANY(@Guilds)
             ORDER BY "EndTime"
             LIMIT @Limit)
            UNION ALL
            (SELECT 'Thread' AS "Kind", {ItemColumns},
                    NULL::bigint AS "PreviouslyAllowed", NULL::bigint AS "PreviouslyDenied"
             FROM "Settings"."ThreadLocks"
             WHERE "State" IN ('Pending', 'Active') AND "EndTime" <= @Now AND "GuildId" = ANY(@Guilds)
             ORDER BY "EndTime"
             LIMIT @Limit)
            """,
            new
            {
                Now = now,
                Guilds = DatabaseColumns.Ids(guilds),
                Limit = limit,
            }
        );

    public const string DueName = "Locks.Due";
    public const string ChannelInForceName = "ChannelLocks.InForce";
    public const string ThreadInForceName = "ThreadLocks.InForce";
    public const string ChannelLatestName = "ChannelLocks.Latest";
    public const string ThreadsInForceName = "ThreadLocks.InForceInGuild";
    public const string ChannelReplaceName = "ChannelLocks.ReplaceInForce";
    public const string ChannelInsertName = "ChannelLocks.InsertPending";
    public const string ThreadReplaceName = "ThreadLocks.ReplaceInForce";
    public const string ThreadInsertName = "ThreadLocks.InsertActive";
    public const string ChannelActivateName = "ChannelLocks.Activate";
    public const string ChannelExpireName = "ChannelLocks.Expire";
    public const string ThreadExpireName = "ThreadLocks.Expire";
    public const string ChannelRemoveName = "ChannelLocks.Remove";
    public const string ThreadRemoveName = "ThreadLocks.Remove";
    public const string ChannelFailedName = "ChannelLocks.Failed";
    public const string StrandedGuildsName = "Locks.StrandedGuilds";
    public const string ExpireStrandedChannelsName = "ChannelLocks.ExpireStranded";
    public const string ExpireStrandedThreadsName = "ThreadLocks.ExpireStranded";
    public const string ChannelsBotRemovedSinceName = "ChannelLocks.BotRemovedSince";

    private const string ChannelColumns =
        ItemColumns
        + """
            , "PreviouslyAllowed", "PreviouslyDenied"
            """;

    private const string ItemColumns = """
        "GuildId", "ChannelId", "SetAt", "Reason", "ModeratorId", "EndTime", "State", "ActivatedAt", "EndedAt",
        "RemovedBy", "RemoveReason", "Attempts", "NextAttemptAt", "LastFailure"
        """;

    /// <summary>The channel's lock in force, if any.</summary>
    public static Sql ChannelInForce(GuildId guild, ChannelId channel) =>
        Sql.Read(
            ChannelInForceName,
            $"""
            SELECT {ChannelColumns}
            FROM "Settings"."ChannelLocks"
            WHERE "GuildId" = @Guild AND "ChannelId" = @Channel AND "State" IN ('Pending', 'Active')
            """,
            new { Guild = guild, Channel = channel }
        );

    /// <summary>The thread's lock in force, if any.</summary>
    public static Sql ThreadInForce(GuildId guild, ChannelId thread) =>
        Sql.Read(
            ThreadInForceName,
            $"""
            SELECT {ItemColumns}
            FROM "Settings"."ThreadLocks"
            WHERE "GuildId" = @Guild AND "ChannelId" = @Channel AND "State" IN ('Pending', 'Active')
            """,
            new { Guild = guild, Channel = thread }
        );

    /// <summary>
    ///     The channel's newest lock, whatever its state: <c>/Unlock</c> finishes an expiry that gave up.
    /// </summary>
    public static Sql ChannelLatest(GuildId guild, ChannelId channel) =>
        Sql.Read(
            ChannelLatestName,
            $"""
            SELECT {ChannelColumns}
            FROM "Settings"."ChannelLocks"
            WHERE "GuildId" = @Guild AND "ChannelId" = @Channel
            ORDER BY "SetAt" DESC
            LIMIT 1
            """,
            new { Guild = guild, Channel = channel }
        );

    /// <summary>The guild's locked threads and when each lock ends: the index's load.</summary>
    public static Sql ThreadsInForce(GuildId guild, DateTimeOffset now) =>
        Sql.Read(
            ThreadsInForceName,
            """
            SELECT "ChannelId", "EndTime"
            FROM "Settings"."ThreadLocks"
            WHERE "GuildId" = @Guild AND "State" IN ('Pending', 'Active') AND "EndTime" > @Now
            """,
            new { Guild = guild, Now = now }
        );

    /// <summary>
    ///     Records a channel lock in one transaction: the lock in force on the channel is replaced (Removed, by this
    ///     lock's moderator, at its time), and the new one is inserted Pending, leased to the command so the processor
    ///     leaves the first try to it. The new lock keeps the replaced one's captured overwrite, so an unlock after two
    ///     locks restores the state from before the first. Never retried.
    /// </summary>
    public static Func<IDatabaseSession, IO<ChannelLock>> RecordChannel(
        NewChannelLock channelLock
    ) =>
        session =>
            from replaced in session.QueryOptional<CapturedRecord>(
                ReplaceChannel(channelLock.Order)
            )
            let kept = replaced.Match(
                previous =>
                    channelLock with
                    {
                        PreviouslyAllowed = new PreviouslyAllowedPermissions(
                            previous.PreviouslyAllowed
                        ),
                        PreviouslyDenied = new PreviouslyDeniedPermissions(
                            previous.PreviouslyDenied
                        ),
                    },
                () => channelLock
            )
            from _ in session.Execute(InsertChannel(kept))
            select RecordedChannel(kept);

    /// <summary>The channel's lock in force is ended by the new one, which takes its captured overwrite.</summary>
    public static Sql ReplaceChannel(LockOrder order) =>
        Sql.Write(
            ChannelReplaceName,
            """
            UPDATE "Settings"."ChannelLocks"
            SET "State" = 'Removed', "EndedAt" = @SetAt, "RemovedBy" = @SetBy, "NextAttemptAt" = NULL
            WHERE "GuildId" = @Guild AND "ChannelId" = @Channel AND "State" IN ('Pending', 'Active')
            RETURNING "PreviouslyAllowed", "PreviouslyDenied"
            """,
            new
            {
                order.Guild,
                order.Channel,
                order.SetAt,
                order.SetBy,
            }
        );

    public static Sql InsertChannel(NewChannelLock channelLock) =>
        Sql.Write(
            ChannelInsertName,
            """
            INSERT INTO "Settings"."ChannelLocks"
                ("GuildId", "ChannelId", "SetAt", "Reason", "ModeratorId", "EndTime", "PreviouslyAllowed",
                 "PreviouslyDenied", "State", "NextAttemptAt")
            VALUES (@Guild, @Channel, @SetAt, @Reason, @SetBy, @EndTime, @Allowed, @Denied, 'Pending', @LeasedUntil)
            """,
            new
            {
                channelLock.Order.Guild,
                channelLock.Order.Channel,
                channelLock.Order.SetAt,
                Reason = ReasonOf(channelLock.Order),
                channelLock.Order.SetBy,
                channelLock.Order.EndTime,
                Allowed = channelLock.PreviouslyAllowed.Permissions,
                Denied = channelLock.PreviouslyDenied.Permissions,
                LeasedUntil = channelLock.Order.SetAt + OutboxSchedule.Lease,
            }
        );

    private static string? ReasonOf(LockOrder order) =>
        order.Reason.Map(reason => reason.Value).OrNull();

    /// <summary>The channel lock as the insert left it: Pending, leased.</summary>
    private static ChannelLock RecordedChannel(NewChannelLock channelLock) =>
        new(
            channelLock.Order.Guild,
            channelLock.Order.Channel,
            channelLock.Order.Reason,
            channelLock.Order.SetBy,
            channelLock.Order.SetAt,
            channelLock.Order.EndTime,
            channelLock.PreviouslyAllowed,
            channelLock.PreviouslyDenied,
            new ItemState.Pending()
        )
        {
            Retry = OutboxRetry.None with
            {
                NextAttempt = channelLock.Order.SetAt + OutboxSchedule.Lease,
            },
        };

    /// <summary>
    ///     Records a thread lock in one transaction: the thread's lock in force replaced, the new one Active.
    /// </summary>
    public static Func<IDatabaseSession, IO<ThreadLock>> RecordThread(NewThreadLock threadLock) =>
        session =>
            from _ in session.Execute(ReplaceThread(threadLock.Order))
            from __ in session.Execute(InsertThread(threadLock))
            select RecordedThread(threadLock);

    public static Sql ReplaceThread(LockOrder order) =>
        Sql.Write(
            ThreadReplaceName,
            """
            UPDATE "Settings"."ThreadLocks"
            SET "State" = 'Removed', "EndedAt" = @SetAt, "RemovedBy" = @SetBy, "NextAttemptAt" = NULL
            WHERE "GuildId" = @Guild AND "ChannelId" = @Channel AND "State" IN ('Pending', 'Active')
            """,
            new
            {
                order.Guild,
                order.Channel,
                order.SetAt,
                order.SetBy,
            }
        );

    /// <summary>A thread lock is Active from its commit: nothing is sent to Discord.</summary>
    public static Sql InsertThread(NewThreadLock threadLock) =>
        Sql.Write(
            ThreadInsertName,
            """
            INSERT INTO "Settings"."ThreadLocks"
                ("GuildId", "ChannelId", "SetAt", "Reason", "ModeratorId", "EndTime", "State", "ActivatedAt")
            VALUES (@Guild, @Channel, @SetAt, @Reason, @SetBy, @EndTime, 'Active', @SetAt)
            """,
            new
            {
                threadLock.Order.Guild,
                threadLock.Order.Channel,
                threadLock.Order.SetAt,
                Reason = ReasonOf(threadLock.Order),
                threadLock.Order.SetBy,
                threadLock.Order.EndTime,
            }
        );

    private static ThreadLock RecordedThread(NewThreadLock threadLock) =>
        new(
            threadLock.Order.Guild,
            threadLock.Order.Channel,
            threadLock.Order.Reason,
            threadLock.Order.SetBy,
            threadLock.Order.SetAt,
            threadLock.Order.EndTime,
            new ItemState.Active(threadLock.Order.SetAt)
        );

    /// <summary>Pending → Active, with the retry state cleared. 0 rows: already Active, or ended meanwhile.</summary>
    public static Sql ActivateChannel(ChannelLock channelLock, DateTimeOffset at) =>
        Sql.Write(
            ChannelActivateName,
            """
            UPDATE "Settings"."ChannelLocks"
            SET "State" = 'Active', "ActivatedAt" = @At, "Attempts" = 0, "NextAttemptAt" = NULL, "LastFailure" = NULL
            WHERE "GuildId" = @Guild AND "ChannelId" = @Channel AND "SetAt" = @SetAt AND "State" = 'Pending'
            """,
            new
            {
                channelLock.Guild,
                channelLock.Channel,
                channelLock.SetAt,
                At = at,
            }
        );

    /// <summary>
    ///     In force → Expired. <paramref name="gaveUp" /> is why when the expiry couldn't do its work. 0 rows: removed
    ///     meanwhile.
    /// </summary>
    public static Sql ExpireChannel(
        ChannelLock channelLock,
        DateTimeOffset at,
        Option<ItemFailure> gaveUp
    ) =>
        Expire(
            ChannelExpireName,
            "ChannelLocks",
            channelLock.Guild,
            channelLock.Channel,
            channelLock.SetAt,
            at,
            gaveUp
        );

    private static Sql Expire(
        string name,
        string table,
        GuildId guild,
        ChannelId channel,
        DateTimeOffset setAt,
        DateTimeOffset at,
        Option<ItemFailure> gaveUp
    ) =>
        Sql.Write(
            name,
            $"""
            UPDATE "Settings"."{table}"
            SET "State" = 'Expired', "EndedAt" = @At, "NextAttemptAt" = NULL, "LastFailure" = @GaveUp
            WHERE "GuildId" = @Guild AND "ChannelId" = @Channel AND "SetAt" = @SetAt
              AND "State" IN ('Pending', 'Active')
            """,
            new
            {
                Guild = guild,
                Channel = channel,
                SetAt = setAt,
                At = at,
                GaveUp = gaveUp.Map(failure => failure.ToString()).OrNull(),
            }
        );

    /// <summary>In force → Expired; <c>TargetGone</c> when the thread was deleted. 0 rows: removed meanwhile.</summary>
    public static Sql ExpireThread(
        ThreadLock threadLock,
        DateTimeOffset at,
        Option<ItemFailure> gaveUp
    ) =>
        Expire(
            ThreadExpireName,
            "ThreadLocks",
            threadLock.Guild,
            threadLock.Channel,
            threadLock.SetAt,
            at,
            gaveUp
        );

    /// <summary>
    ///     <c>/Unlock</c>: in force → Removed, with the reason. 0 rows: nothing in force, which counts as done.
    /// </summary>
    public static Sql RemoveChannel(
        GuildId guild,
        ChannelId channel,
        ModeratorId by,
        Option<ModerationReason> reason,
        DateTimeOffset at
    ) => Remove(ChannelRemoveName, "ChannelLocks", guild, channel, by, reason, at);

    private static Sql Remove(
        string name,
        string table,
        GuildId guild,
        ChannelId channel,
        ModeratorId by,
        Option<ModerationReason> reason,
        DateTimeOffset at
    ) =>
        Sql.Write(
            name,
            $"""
            UPDATE "Settings"."{table}"
            SET "State" = 'Removed', "EndedAt" = @At, "RemovedBy" = @By, "RemoveReason" = @Reason,
                "NextAttemptAt" = NULL
            WHERE "GuildId" = @Guild AND "ChannelId" = @Channel AND "State" IN ('Pending', 'Active')
            """,
            new
            {
                Guild = guild,
                Channel = channel,
                By = by,
                Reason = reason.Map(value => value.Value).OrNull(),
                At = at,
            }
        );

    public static Sql RemoveThread(
        GuildId guild,
        ChannelId thread,
        ModeratorId by,
        Option<ModerationReason> reason,
        DateTimeOffset at
    ) => Remove(ThreadRemoveName, "ThreadLocks", guild, thread, by, reason, at);

    /// <summary>One try used, from the state it was read in. 0 rows: it moved on meanwhile.</summary>
    public static Sql FailedChannel(
        ChannelLock channelLock,
        DateTimeOffset next,
        ItemFailure failure
    ) =>
        Sql.Write(
            ChannelFailedName,
            """
            UPDATE "Settings"."ChannelLocks"
            SET "Attempts" = "Attempts" + 1, "NextAttemptAt" = @Next, "LastFailure" = @Failure
            WHERE "GuildId" = @Guild AND "ChannelId" = @Channel AND "SetAt" = @SetAt AND "State" = @State
            """,
            new
            {
                channelLock.Guild,
                channelLock.Channel,
                channelLock.SetAt,
                Next = next,
                Failure = failure.ToString(),
                State = ItemRecords.StateName(channelLock.State),
            }
        );

    /// <summary>The servers the bot isn't in that hold a channel or thread lock in force past its end.</summary>
    public static Sql StrandedGuilds(Seq<GuildId> joined, DateTimeOffset now) =>
        Sql.Read(
            StrandedGuildsName,
            """
            SELECT "GuildId" FROM "Settings"."ChannelLocks"
            WHERE "State" IN ('Pending', 'Active') AND "EndTime" <= @Now AND NOT ("GuildId" = ANY(@Joined))
            UNION
            SELECT "GuildId" FROM "Settings"."ThreadLocks"
            WHERE "State" IN ('Pending', 'Active') AND "EndTime" <= @Now AND NOT ("GuildId" = ANY(@Joined))
            """,
            new { Now = now, Joined = DatabaseColumns.Ids(joined) }
        );

    /// <summary>
    ///     The server's channel locks in force past their end → Expired at their end, with <c>BotRemoved</c>: the
    ///     overwrite was never restored, and the saved one stays on the row. Returns each channel and end.
    /// </summary>
    public static Sql ExpireStrandedChannels(GuildId guild, DateTimeOffset now) =>
        ExpireStranded(ExpireStrandedChannelsName, "ChannelLocks", "'BotRemoved'", guild, now);

    private static Sql ExpireStranded(
        string name,
        string table,
        string failure,
        GuildId guild,
        DateTimeOffset now
    ) =>
        Sql.Write(
            name,
            $"""
            UPDATE "Settings"."{table}"
            SET "State" = 'Expired', "EndedAt" = "EndTime", "NextAttemptAt" = NULL, "LastFailure" = {failure}
            WHERE "GuildId" = @Guild AND "State" IN ('Pending', 'Active') AND "EndTime" <= @Now
            RETURNING "ChannelId", "EndTime"
            """,
            new { Guild = guild, Now = now }
        );

    /// <summary>The server's thread locks in force past their end → Expired at their end; a thread lock needs no undo.</summary>
    public static Sql ExpireStrandedThreads(GuildId guild, DateTimeOffset now) =>
        ExpireStranded(ExpireStrandedThreadsName, "ThreadLocks", "NULL", guild, now);

    /// <summary>The server's channel locks that ended at or after <paramref name="since" /> while the bot was out of it.</summary>
    public static Sql ChannelsBotRemovedSince(GuildId guild, DateTimeOffset since) =>
        Sql.Read(
            ChannelsBotRemovedSinceName,
            """
            SELECT "ChannelId", "EndTime"
            FROM "Settings"."ChannelLocks"
            WHERE "GuildId" = @Guild AND "State" = 'Expired' AND "LastFailure" = 'BotRemoved' AND "EndedAt" >= @Since
            ORDER BY "EndTime", "ChannelId"
            """,
            new { Guild = guild, Since = since }
        );

    /// <summary>A lock expired while the bot was out of its server.</summary>
    public sealed record StrandedLockRecord(ChannelId ChannelId, DateTimeOffset EndTime);

    /// <summary>The replaced lock's captured overwrite.</summary>
    public sealed record CapturedRecord(long PreviouslyAllowed, long PreviouslyDenied);

    /// <summary>A locked thread and when its lock ends, for the index's load.</summary>
    public sealed record LockedThreadRecord(ChannelId ChannelId, DateTimeOffset EndTime);

    /// <summary>
    ///     A channel lock row as Dapper reads it: states and failures as their names.
    /// </summary>
    public sealed record ChannelLockRecord(
        GuildId GuildId,
        ChannelId ChannelId,
        DateTimeOffset SetAt,
        string? Reason,
        ModeratorId ModeratorId,
        DateTimeOffset EndTime,
        string State,
        DateTimeOffset? ActivatedAt,
        DateTimeOffset? EndedAt,
        Option<ModeratorId> RemovedBy,
        string? RemoveReason,
        int Attempts,
        DateTimeOffset? NextAttemptAt,
        string? LastFailure,
        long PreviouslyAllowed,
        long PreviouslyDenied
    )
    {
        public ChannelLock ToLock() =>
            new(
                this.GuildId,
                this.ChannelId,
                ItemRecords.Reason(this.Reason),
                this.ModeratorId,
                this.SetAt,
                this.EndTime,
                new PreviouslyAllowedPermissions(this.PreviouslyAllowed),
                new PreviouslyDeniedPermissions(this.PreviouslyDenied),
                ItemRecords.State(
                    this.State,
                    this.ActivatedAt,
                    this.EndedAt,
                    this.RemovedBy,
                    this.RemoveReason,
                    "ChannelLocks"
                )
            )
            {
                Retry = ItemRecords.Retry(this.Attempts, this.NextAttemptAt, this.LastFailure),
            };
    }

    /// <summary>A thread lock row as Dapper reads it.</summary>
    /// <summary>A row of <see cref="Due" />: a channel lock or a thread lock, by <see cref="Kind" />.</summary>
    public sealed record DueRecord(
        string Kind,
        GuildId GuildId,
        ChannelId ChannelId,
        DateTimeOffset SetAt,
        string? Reason,
        ModeratorId ModeratorId,
        DateTimeOffset EndTime,
        string State,
        DateTimeOffset? ActivatedAt,
        DateTimeOffset? EndedAt,
        Option<ModeratorId> RemovedBy,
        string? RemoveReason,
        int Attempts,
        DateTimeOffset? NextAttemptAt,
        string? LastFailure,
        long? PreviouslyAllowed,
        long? PreviouslyDenied
    )
    {
        /// <summary>The channel lock, when the row is one.</summary>
        public Option<ChannelLock> ChannelLock =>
            this.Kind == "Channel"
                ? new ChannelLockRecord(
                    this.GuildId,
                    this.ChannelId,
                    this.SetAt,
                    this.Reason,
                    this.ModeratorId,
                    this.EndTime,
                    this.State,
                    this.ActivatedAt,
                    this.EndedAt,
                    this.RemovedBy,
                    this.RemoveReason,
                    this.Attempts,
                    this.NextAttemptAt,
                    this.LastFailure,
                    this.PreviouslyAllowed ?? 0,
                    this.PreviouslyDenied ?? 0
                ).ToLock()
                : None;

        /// <summary>The thread lock, when the row is one.</summary>
        public Option<ThreadLock> ThreadLock =>
            this.Kind == "Thread"
                ? new ThreadLockRecord(
                    this.GuildId,
                    this.ChannelId,
                    this.SetAt,
                    this.Reason,
                    this.ModeratorId,
                    this.EndTime,
                    this.State,
                    this.ActivatedAt,
                    this.EndedAt,
                    this.RemovedBy,
                    this.RemoveReason,
                    this.Attempts,
                    this.NextAttemptAt,
                    this.LastFailure
                ).ToLock()
                : None;
    }

    public sealed record ThreadLockRecord(
        GuildId GuildId,
        ChannelId ChannelId,
        DateTimeOffset SetAt,
        string? Reason,
        ModeratorId ModeratorId,
        DateTimeOffset EndTime,
        string State,
        DateTimeOffset? ActivatedAt,
        DateTimeOffset? EndedAt,
        Option<ModeratorId> RemovedBy,
        string? RemoveReason,
        int Attempts,
        DateTimeOffset? NextAttemptAt,
        string? LastFailure
    )
    {
        public ThreadLock ToLock() =>
            new(
                this.GuildId,
                this.ChannelId,
                ItemRecords.Reason(this.Reason),
                this.ModeratorId,
                this.SetAt,
                this.EndTime,
                ItemRecords.State(
                    this.State,
                    this.ActivatedAt,
                    this.EndedAt,
                    this.RemovedBy,
                    this.RemoveReason,
                    "ThreadLocks"
                )
            )
            {
                Retry = ItemRecords.Retry(this.Attempts, this.NextAttemptAt, this.LastFailure),
            };
    }
}
