// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Settings.Domain;

/// <summary>
///     A stored channel lock: one row per lock, which moves through <see cref="ItemState" /> (TD-1, spec 2.2). The
///     permissions are the @everyone overwrite's from before the lock, which the unlock restores. Its key is the
///     channel and the time it was set.
/// </summary>
public sealed record ChannelLock(
    GuildId GuildId,
    ChannelId ChannelId,
    ModerationReason? Reason,
    ModeratorId ModeratorId,
    DateTimeOffset SetAt,
    DateTimeOffset EndTime,
    PreviouslyAllowedPermissions PreviouslyAllowed,
    PreviouslyDeniedPermissions PreviouslyDenied,
    ItemState State)
{
    /// <summary>The outbox's progress on it (TD-4, spec 3.5). None for a lock nothing has had to retry.</summary>
    public OutboxRetry Retry { get; init; } = OutboxRetry.None;

    public bool InForce => this.State.InForce;

    public Fin<ChannelLock> Activate(DateTimeOffset at)
        => this.State.Activate(at).Map(state => this with { State = state });

    public Fin<ChannelLock> Expire(DateTimeOffset at)
        => this.State.Expire(at).Map(state => this with { State = state });

    public Fin<ChannelLock> Remove(ModeratorId by, ModerationReason? reason, DateTimeOffset at)
        => this.State.Remove(by, reason, at).Map(state => this with { State = state });
}

/// <summary>
///     What a channel or thread lock is about to be (Q31, spec 3.5 section 3.3). The set time is held as Postgres stores
///     it, to the microsecond, because it's part of the lock's key.
/// </summary>
public sealed record LockOrder
{
    public LockOrder(GuildId guild, ChannelId channel, ModeratorId setBy, DateTimeOffset setAt,
        ModerationDuration duration, Option<ModerationReason> reason)
    {
        this.Guild = guild;
        this.Channel = channel;
        this.SetBy = setBy;
        this.SetAt = ItemState.Stored(setAt);
        this.Duration = duration;
        this.Reason = reason;
    }

    public GuildId Guild { get; }
    public ChannelId Channel { get; }
    public ModeratorId SetBy { get; }
    public DateTimeOffset SetAt { get; }
    public ModerationDuration Duration { get; }
    public Option<ModerationReason> Reason { get; }

    /// <summary>The set time plus the duration (Q31), so it can't come before the set time.</summary>
    public DateTimeOffset EndTime => this.SetAt + this.Duration.Value;
}

/// <summary>
///     A channel lock to record: the order and the lock bits of @everyone's overwrite from before it. Can't fail
///     (TD-5): Q31 removed its only rule. A lock on a locked channel keeps the first lock's bits instead (MOD-151),
///     which the insert takes from the row it replaces.
/// </summary>
public sealed record NewChannelLock(
    LockOrder Order,
    PreviouslyAllowedPermissions PreviouslyAllowed,
    PreviouslyDeniedPermissions PreviouslyDenied);

public readonly record struct PreviouslyAllowedPermissions(long Permissions);

public readonly record struct PreviouslyDeniedPermissions(long Permissions);
