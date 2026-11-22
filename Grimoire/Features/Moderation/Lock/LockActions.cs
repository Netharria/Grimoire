// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation.Lock;

/// <summary>What happened when a channel's overwrite was to be set (spec 3.5, section 3.4). Never a failure.</summary>
public abstract record LockApplication
{
    private LockApplication()
    {
    }

    /// <summary>The channel is locked. <paramref name="Activated" /> is false when the Active update itself failed.</summary>
    public sealed record Applied(DateTimeOffset At, bool Activated = true) : LockApplication;

    /// <summary>
    ///     Not applied yet; the processor retries. <paramref name="Failure" /> is what a retry stores, None for an
    ///     outage, which doesn't use up a try (TD-4).
    /// </summary>
    public sealed record Queued(Error Error, Option<ItemFailure> Failure) : LockApplication
    {
        public static Queued Of(Error error) => new(error, ItemFailures.Of(error));
    }

    /// <summary>The channel was deleted: the lock ends at once, with <c>TargetGone</c>.</summary>
    public sealed record ChannelGone : LockApplication;
}

/// <summary>What restoring an ended channel lock came to (spec 3.5, section 3.4).</summary>
public abstract record RestoreOutcome
{
    private RestoreOutcome()
    {
    }

    /// <summary>The overwrite is as it was before the lock, or already was.</summary>
    public sealed record Restored(ChannelSnapshot Channel) : RestoreOutcome;

    /// <summary>The channel was deleted: there's nothing to restore, and retrying wouldn't change that.</summary>
    public sealed record ChannelGone : RestoreOutcome;

    /// <summary>Discord refused or failed; the caller decides whether to retry.</summary>
    public sealed record Failed(Error Error) : RestoreOutcome;
}

/// <summary>What the processor does with a due channel lock (spec 3.5, section 3.4).</summary>
public abstract record LockWork
{
    private LockWork()
    {
    }

    /// <summary>Pending, its end still ahead: lock the channel.</summary>
    public sealed record Apply(ChannelLock Lock) : LockWork;

    /// <summary>In force, its end reached: restore the channel and expire the lock.</summary>
    public sealed record Lift(ChannelLock Lock) : LockWork;

    /// <summary>Not due: the query shouldn't have returned it.</summary>
    public sealed record Nothing : LockWork;

    [Pure]
    public static LockWork Decide(ChannelLock channelLock, DateTimeOffset now) => channelLock.State switch
    {
        ItemState.Pending or ItemState.Active when channelLock.EndTime <= now => new Lift(channelLock),
        ItemState.Pending => new Apply(channelLock),
        _ => new Nothing()
    };
}

/// <summary>The words for a lock that isn't on yet, from the error's case (DD-10: errors carry no wording). Pure.</summary>
public static class LockWording
{
    [Pure]
    public static Option<string> Status(LockApplication application) => application switch
    {
        LockApplication.Applied => None,
        LockApplication.Queued(var error, _) => $"Queued: {Why(error)}. I'll keep trying until the lock ends.",
        LockApplication.ChannelGone => "The channel no longer exists, so the lock has ended.",
        _ => throw new UnreachableException($"Unhandled lock application {application}.")
    };

    [Pure]
    public static string Why(Error error) => error switch
    {
        Unavailable => "Discord didn't answer",
        Forbidden => "I'm not allowed to change this channel's permissions",
        _ => "something went wrong"
    };
}

/// <summary>The overwrites' parts a lock reads (spec 3.5, section 2.1). Pure.</summary>
public static class Overwrites
{
    /// <summary>@everyone's overwrite (the role whose id is the guild's); None/None when the channel has none.</summary>
    [Pure]
    public static Overwrite Everyone(Seq<OverwriteSnapshot> overwrites, GuildId guild) =>
        overwrites.Find(entry => entry.Target is OverwriteTarget.Role(var role) && role.Value == guild.Value)
            .Map(entry => entry.Value)
            .IfNone(Overwrite.None);

    /// <summary>What the bot's own overwrites allow: its member's and its roles' (Discord's Manage Roles exception).</summary>
    [Pure]
    public static DiscordPermissions BotAllows(Seq<OverwriteSnapshot> overwrites, MemberSnapshot bot) =>
        overwrites
            .Filter(entry => entry.Target switch
            {
                OverwriteTarget.Member(var user) => user == bot.User.Id,
                OverwriteTarget.Role(var role) => bot.Roles.Exists(held => held == role),
                _ => false
            })
            .Fold(DiscordPermissions.None, (allows, entry) => allows | entry.Value.Allowed);
}

/// <summary>
///     The one way to record, lock and restore a channel or thread (spec 3.5, KI-55's order): record first, then
///     apply. Used by <c>/Lock</c>, <c>/Unlock</c> and the processor, beside <c>MuteActions</c>.
/// </summary>
public static class LockActions<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ILogIO>,
    Has<Eff<RT>, ITimeIO>, Has<Eff<RT>, IThreadLockIO>
{
    private const string Category = "Grimoire.Moderation.Lock";

    /// <summary>The audit-log reason when a lock ends by itself.</summary>
    public const string ExpiredReason = "Lock expired";

    /// <summary>The replaced lock (if any) and a Pending one, in one transaction. Never retried.</summary>
    public static Eff<RT, ChannelLock> Record(NewChannelLock channelLock) =>
        Db<RT>.Transaction(LockSql.RecordChannel(channelLock));

    /// <summary>The replaced lock (if any) and an Active one, then the index, so the next message is deleted.</summary>
    public static Eff<RT, ThreadLock> Record(NewThreadLock threadLock) =>
        from recorded in Db<RT>.Transaction(LockSql.RecordThread(threadLock))
        from _ in ThreadLocks<RT>.Add(recorded.GuildId, recorded.ChannelId, recorded.EndTime)
        select recorded;

    /// <summary>@everyone's overwrite on the channel, as it is now.</summary>
    public static Eff<RT, Overwrite> EveryoneOf(GuildId guild, ChannelId channel) =>
        Discord<RT>.GetOverwrites(guild, channel).Map(overwrites => Overwrites.Everyone(overwrites, guild));

    /// <summary>
    ///     Denies the lock set on <paramref name="current" /> and, for a Pending lock, makes it Active (TD-1). For callers
    ///     that already hold the overwrite, as <c>/Lock</c> does. Never fails: a deleted channel is
    ///     <see cref="LockApplication.ChannelGone" />, any other failure <see cref="LockApplication.Queued" />.
    /// </summary>
    public static Eff<RT, LockApplication> Set(ChannelLock channelLock, DiscordPermissions lockSet, Overwrite current,
        string auditReason) =>
        OutboxSteps<RT>.Settled(
            from _ in LockPermissions.IsLocked(current, lockSet)
                ? Effect.Done<RT>()
                : Discord<RT>.SetEveryoneOverwrite(channelLock.GuildId, channelLock.ChannelId,
                    LockPermissions.Locked(current, lockSet), auditReason)
            from at in Clock<RT>.UtcNow
            from activated in ActivateIfPending(channelLock, at)
            select (LockApplication)new LockApplication.Applied(at, activated),
            Unapplied);

    /// <summary>Looks the channel and its overwrite up, then <see cref="Set" />s it. Never fails. The processor's apply.</summary>
    public static Eff<RT, LockApplication> Apply(ChannelLock channelLock, string auditReason) =>
        OutboxSteps<RT>.Settled(
            from channel in Discord<RT>.GetChannel(channelLock.ChannelId)
            from application in LockTarget.Of(channel).ToFin().Match(
                Succ: target => target is LockTarget.Channel locked
                    ? EveryoneOf(channelLock.GuildId, channelLock.ChannelId)
                        .Bind(current => Set(channelLock, locked.LockSet, current, auditReason))
                    // Only a channel lock can be Pending; a thread has no overwrite to set (OQ-9).
                    : Eff<RT, LockApplication>.Pure(new LockApplication.ChannelGone()),
                Fail: _ => Eff<RT, LockApplication>.Pure(new LockApplication.ChannelGone()))
            select application,
            Unapplied);

    /// <summary>
    ///     Puts the lock set's bits back as they were before the lock; every other bit stays as it is now. No request
    ///     when there's nothing to restore, or when the channel is a thread (a legacy lock, OQ-9). Fails on Discord's
    ///     failures: <c>/Unlock</c> refuses, and the processor's <see cref="Lift" /> settles them.
    /// </summary>
    public static Eff<RT, Unit> Restore(ChannelLock channelLock, ChannelSnapshot channel, string auditReason)
    {
        if (LockTarget.Of(channel).ToFin() is not Fin<LockTarget>.Succ(LockTarget.Channel target))
            return Effect.Done<RT>();

        return from current in EveryoneOf(channelLock.GuildId, channelLock.ChannelId)
            from _ in LockPermissions.IsRestored(current, CapturedOverwrite.Of(channelLock), target.LockSet)
                ? Effect.Done<RT>()
                : Discord<RT>.SetEveryoneOverwrite(channelLock.GuildId, channelLock.ChannelId,
                    LockPermissions.Restored(current, CapturedOverwrite.Of(channelLock), target.LockSet),
                    auditReason)
            select unit;
    }

    /// <summary>Restores an ended lock's channel. Never fails: the processor decides about retries.</summary>
    public static Eff<RT, RestoreOutcome> Lift(ChannelLock channelLock) =>
        OutboxSteps<RT>.Settled(
            from channel in Discord<RT>.GetChannel(channelLock.ChannelId)
            from _ in Restore(channelLock, channel, ExpiredReason)
            select (RestoreOutcome)new RestoreOutcome.Restored(channel),
            error => error is NotFound ? new RestoreOutcome.ChannelGone() : new RestoreOutcome.Failed(error));

    private static LockApplication Unapplied(Error error) =>
        error is NotFound ? new LockApplication.ChannelGone() : LockApplication.Queued.Of(error);

    /// <summary>A Pending lock becomes Active; an Active one (a re-lock) has nothing to activate.</summary>
    private static Eff<RT, bool> ActivateIfPending(ChannelLock channelLock, DateTimeOffset at) =>
        channelLock.State is ItemState.Pending ? Activate(channelLock, at) : Eff<RT, bool>.Pure(true);

    /// <summary>
    ///     The overwrite is set, so a failed update doesn't undo the lock: the row stays Pending, and the processor
    ///     reads the overwrite, finds it locked, sends nothing, and activates it.
    /// </summary>
    private static Eff<RT, bool> Activate(ChannelLock channelLock, DateTimeOffset at) =>
        Boundary<RT>.Attempt(Db<RT>.Execute(LockSql.ActivateChannel(channelLock, at)))
            .Bind(result => result.Match(
                Succ: _ => Eff<RT, bool>.Pure(true),
                Fail: error => OutboxSteps<RT>.RethrowAtShutdown(error).Bind(_ =>
                    Log<RT>.Warning(Category, Boundary<RT>.ExceptionOf(error),
                            "Locked channel {ChannelId} in guild {GuildId}, but could not mark its lock Active: "
                            + "{Reason}", channelLock.ChannelId.Value, channelLock.GuildId.Value, error.Message)
                        .Map(_ => false))));
}
