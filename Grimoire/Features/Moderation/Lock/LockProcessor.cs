// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using Grimoire.Features.Moderation.Mute;
using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Functional.Workers;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation.Lock;

/// <summary>
///     The lock outbox's worker (spec 3.5, section 2.4), replacing <c>LockBackgroundTasks</c>. Every 5 seconds it reads
///     the due locks of the bot's guilds and runs each as its own item: a Pending channel lock is applied, an ended one
///     restored, an ended thread lock expired. Retries live on the row, so a restart keeps them.
/// </summary>
internal sealed class LockProcessor(GrimoireEnv env, OutboxBacklog backlog)
    : EffectBackgroundService(env, TimeSpan.FromSeconds(5))
{
    /// <summary>The most locks of each kind one tick takes; the rest wait for the next, earliest end first.</summary>
    public const int Limit = 50;

    protected override Eff<GrimoireRuntime, Unit> Tick() =>
        from guilds in Discord<GrimoireRuntime>.JoinedGuilds
        // Before the guild download there's nothing the bot can reach: today's "keep for later".
        from _ in Effect.Unless(guilds.IsEmpty, this.Process(guilds))
        select unit;

    private Eff<GrimoireRuntime, Unit> Process(Seq<GuildId> guilds) =>
        from now in Clock<GrimoireRuntime>.UtcNow
        from channelRows in Db<GrimoireRuntime>.Query<LockSql.ChannelLockRecord>(LockSql.ChannelDue(now, guilds, Limit))
        from threadRows in Db<GrimoireRuntime>.Query<LockSql.ThreadLockRecord>(LockSql.ThreadDue(now, guilds, Limit))
        let channelLocks = channelRows.Map(row => row.ToLock())
        let threadLocks = threadRows.Map(row => row.ToLock())
        from _ in this.RecordBacklog(channelLocks, threadLocks, now)
        from __ in this.ProcessChannels(channelLocks, now)
        from ___ in this.ExpireThreads(threadLocks, now)
        select unit;

    /// <summary>The backlog gauge: how many locks of each kind wait to be applied or lifted.</summary>
    private Eff<GrimoireRuntime, Unit> RecordBacklog(Seq<ChannelLock> channelLocks, Seq<ThreadLock> threadLocks,
        DateTimeOffset now) =>
        Eff<GrimoireRuntime, Unit>.Lift(() =>
        {
            var work = channelLocks.Map(channelLock => LockWork.Decide(channelLock, now));
            backlog.Record(OutboxBacklog.ChannelLockKind, work.Count(item => item is LockWork.Apply),
                work.Count(item => item is LockWork.Lift));
            backlog.Record(OutboxBacklog.ThreadLockKind, 0, threadLocks.Count);
            return unit;
        });

    /// <summary>Each due channel lock as its own item, one after another.</summary>
    private Eff<GrimoireRuntime, Unit> ProcessChannels(Seq<ChannelLock> channelLocks, DateTimeOffset now) =>
        channelLocks.Fold(Effect.Done<GrimoireRuntime>(), (done, channelLock) => done.Bind(_ =>
            this.Items.Item($"channel lock {channelLock.ChannelId.Value}",
                LockProcessing<GrimoireRuntime>.Process(channelLock, now))));

    /// <summary>Each ended thread lock as its own item, one after another.</summary>
    private Eff<GrimoireRuntime, Unit> ExpireThreads(Seq<ThreadLock> threadLocks, DateTimeOffset now) =>
        threadLocks.Fold(Effect.Done<GrimoireRuntime>(), (done, threadLock) => done.Bind(_ =>
            this.Items.Item($"thread lock {threadLock.ChannelId.Value}",
                LockProcessing<GrimoireRuntime>.Expire(threadLock, now))));
}

/// <summary>
///     What the processor does with one due lock, and what it records afterwards (spec 3.5, section 2.4), as
///     <c>MuteProcessing</c> does for mutes. Expected failures (Discord's refusals) are stored on the row and reported to
///     the guild, and the item succeeds; a deleted channel ends the lock at once. Only an outage and a defect fail the
///     item: an outage uses up no try (TD-4), a defect is alerted.
/// </summary>
public static class LockProcessing<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ILogIO>,
    Has<Eff<RT>, ITimeIO>, Has<Eff<RT>, IGuildLogIO>, Has<Eff<RT>, IGuildIssueIO>, Has<Eff<RT>, IThreadLockIO>
{
    private const string Category = "Grimoire.Moderation.Lock";
    private const string Channel = LockTelemetry.Channel;
    private const string Via = LockTelemetry.ViaProcessor;

    public static Eff<RT, Unit> Process(ChannelLock channelLock, DateTimeOffset now) =>
        LockWork.Decide(channelLock, now) switch
        {
            LockWork.Apply => LockActions<RT>.Apply(channelLock, "Lock applied")
                .Bind(application => AfterApply(channelLock, application, now)),
            LockWork.Lift => LockActions<RT>.Lift(channelLock)
                .Bind(outcome => AfterLift(channelLock, outcome, now)),
            _ => Effect.Done<RT>()
        };

    /// <summary>A thread lock's end: Expired, out of the index, then the announcement (spec 3.5, section 2.4).</summary>
    public static Eff<RT, Unit> Expire(ThreadLock threadLock, DateTimeOffset now) =>
        from channel in Effect.OrNone(Discord<RT>.GetChannel(threadLock.ChannelId))
        from rows in Db<RT>.Execute(LockSql.ExpireThread(threadLock, now,
            channel.IsNone ? Some(ItemFailure.TargetGone) : None))
        from _ in ThreadLocks<RT>.Remove(threadLock.GuildId, threadLock.ChannelId)
        from __ in Effect.When(rows == 1,
            from counted in LockTelemetry<RT>.Transition("expired", Via, LockTelemetry.Thread)
            from announced in Effect.ForSome(channel, found => Announce(threadLock.GuildId, found, now))
            select unit)
        select unit;

    private static Eff<RT, Unit> AfterApply(ChannelLock channelLock, LockApplication application, DateTimeOffset now) =>
        application switch
        {
            LockApplication.Applied applied =>
                from _ in Effect.When(applied.Activated, LockTelemetry<RT>.Transition("activated", Via, Channel))
                from __ in Log(channelLock.GuildId, now, LockEmbeds.NowInForceLog(channelLock.ChannelId))
                select unit,
            // A deleted channel can't be locked, and never will be: the lock ends now.
            LockApplication.ChannelGone =>
                Expire(channelLock, now, Some(ItemFailure.TargetGone)).Map(_ => unit),
            LockApplication.Queued(var error, var failure) => failure.Match(
                None: () => Eff<RT, Unit>.Fail(error),
                Some: stored =>
                    from _ in Failed(channelLock,
                        OutboxSchedule.NextApply(channelLock.Retry.Attempts + 1, now, channelLock.EndTime), stored)
                    from __ in Effect.When(stored is ItemFailure.Refused,
                        Report(GuildIssueCatalog.CannotLockChannel(channelLock.GuildId, channelLock.ChannelId)))
                    from ___ in Effect.When(stored is ItemFailure.Defect, Eff<RT, Unit>.Fail(error))
                    select unit),
            _ => throw new UnreachableException($"Unhandled lock application {application}.")
        };

    /// <summary>
    ///     Expired by this restore: say so (in the log for a lock that never applied, in the channel otherwise). Not
    ///     expired: a newer lock replaced it meanwhile, so that one's bits go back on.
    /// </summary>
    private static Eff<RT, Unit> AfterRestore(ChannelLock channelLock, ChannelSnapshot channel, bool expired,
        DateTimeOffset now) =>
        expired
            ? channelLock.State is ItemState.Pending
                ? Log(channelLock.GuildId, now, LockEmbeds.EndedUnappliedLog(channelLock.ChannelId))
                : Announce(channelLock.GuildId, channel, now)
            : ReapplyNewer(channelLock, now);

    private static Eff<RT, Unit> AfterLift(ChannelLock channelLock, RestoreOutcome outcome, DateTimeOffset now) =>
        outcome switch
        {
            RestoreOutcome.Restored(var channel) =>
                from expired in Expire(channelLock, now, None)
                from _ in AfterRestore(channelLock, channel, expired, now)
                select unit,
            // MOD-182: nothing to restore, and no one to tell.
            RestoreOutcome.ChannelGone => Expire(channelLock, now, Some(ItemFailure.TargetGone)).Map(_ => unit),
            RestoreOutcome.Failed(var error) => ItemFailures.Of(error).Match(
                None: () => Eff<RT, Unit>.Fail(error),
                Some: failure => LiftFailed(channelLock, failure, error, now)),
            _ => throw new UnreachableException($"Unhandled restore outcome {outcome}.")
        };

    /// <summary>A refused or failed restore: try again at about 1, 5 and 15 minutes, then give up (TD-4).</summary>
    private static Eff<RT, Unit> LiftFailed(ChannelLock channelLock, ItemFailure failure, Error error,
        DateTimeOffset now) =>
        from _ in OutboxSchedule.NextLift(channelLock.Retry.Attempts + 1, now).Match(
            Some: next => Failed(channelLock, next, failure),
            None: () =>
                from expired in Expire(channelLock, now, Some(failure))
                from __ in Effect.When(expired,
                    GuildLogs<RT>.Post(channelLock.GuildId, GuildLogType.Moderation,
                        Eff<RT, GuildLogMessage>.Pure(GuildLogMessage.Text(channelLock.GuildId,
                            GuildLogType.Moderation, now, LockEmbeds.GaveUpLog(channelLock.ChannelId, failure),
                            GrimoireColor.Red, "Lock ended"))))
                select unit)
        from __ in Effect.When(failure is ItemFailure.Refused,
            Report(GuildIssueCatalog.CannotUnlockChannel(channelLock.GuildId, channelLock.ChannelId)))
        from ___ in Effect.When(failure is ItemFailure.Defect, Eff<RT, Unit>.Fail(error))
        select unit;

    /// <summary>
    ///     The expiry lost a race: an unlock or a newer lock ended this one first. If a newer lock is in force, this
    ///     restore may just have unlocked its channel, so it's set again (spec 3.5, section 2.4; 3.4's OQ-5).
    /// </summary>
    private static Eff<RT, Unit> ReapplyNewer(ChannelLock channelLock, DateTimeOffset now) =>
        from current in Db<RT>.QueryOptional<LockSql.ChannelLockRecord>(
            LockSql.ChannelInForce(channelLock.GuildId, channelLock.ChannelId))
        from _ in Effect.ForSome(
            current.Map(row => row.ToLock()).Filter(newer => newer.SetAt != channelLock.SetAt),
            newer => LockActions<RT>.Apply(newer, "Lock applied").Map(_ => unit))
        select unit;

    /// <summary>
    ///     Expires the lock, recording why when it couldn't do its work. False when it had already ended (a race). A
    ///     refusal or a defect is a give-up, counted as <c>gave_up</c>.
    /// </summary>
    private static Eff<RT, bool> Expire(ChannelLock channelLock, DateTimeOffset now, Option<ItemFailure> why) =>
        from rows in Db<RT>.Execute(LockSql.ExpireChannel(channelLock, now, why))
        from _ in Effect.When(rows == 1,
            LockTelemetry<RT>.Transition(
                why.Exists(failure => failure is ItemFailure.Refused or ItemFailure.Defect) ? "gave_up" : "expired",
                Via, Channel))
        select rows == 1;

    private static Eff<RT, Unit> Failed(ChannelLock channelLock, DateTimeOffset next, ItemFailure failure) =>
        from _ in Telemetry<RT>.Event(TelemetryNames.OutboxFailedEvent,
            Tags.Of((TelemetryNames.OutboxFailure, failure.ToString()),
                (TelemetryNames.Attempt, (channelLock.Retry.Attempts + 1).ToString(CultureInfo.InvariantCulture))))
        from __ in Db<RT>.Execute(LockSql.FailedChannel(channelLock, next, failure))
        select unit;

    /// <summary>
    ///     "Lock on #x has expired." in the channel and the mod log. A category, a forum or a media channel can't hold
    ///     messages, so it's the mod log only. The channel post never fails the expiry, and isn't retried (Q25).
    /// </summary>
    private static Eff<RT, Unit> Announce(GuildId guild, ChannelSnapshot channel, DateTimeOffset now) =>
        from _ in Effect.Unless(channel.Type is DiscordChannelType.Category or DiscordChannelType.GuildForum
                or DiscordChannelType.GuildMedia,
            Boundary<RT>.Quietly(
                Discord<RT>.SendMessage(channel.Id, new DiscordMessageBuilder()
                    .AddEmbed(new DiscordEmbedBuilder().WithDescription(LockEmbeds.ExpiredLog(channel.Id)))).Map(_ => unit),
                Category, "Could not announce the end of the lock in channel {ChannelId}", channel.Id.Value))
        from __ in Log(guild, now, LockEmbeds.ExpiredLog(channel.Id))
        select unit;

    private static Eff<RT, Unit> Report(GuildIssue issue) =>
        Boundary<RT>.Quietly(GuildIssues<RT>.Report(issue), Category, "Could not report guild issue {Code}",
            issue.Code);

    private static Eff<RT, Unit> Log(GuildId guild, DateTimeOffset now, string text) =>
        GuildLogs<RT>.Post(guild, GuildLogType.Moderation,
            Eff<RT, GuildLogMessage>.Pure(GuildLogMessage.Text(guild, GuildLogType.Moderation, now, text)));
}
