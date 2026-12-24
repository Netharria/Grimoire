// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Domain;

/// <summary>
///     A stored channel lock: one row per lock, which moves through <see cref="ItemState" />. The permissions are the
///     @everyone overwrite's from before the lock, which the unlock restores. Its key is the channel and the time it
///     was set.
/// </summary>
public sealed record ChannelLock(
    GuildId Guild,
    ChannelId Channel,
    Option<ModerationReason> Reason,
    ModeratorId SetBy,
    DateTimeOffset SetAt,
    DateTimeOffset EndTime,
    PreviouslyAllowedPermissions PreviouslyAllowed,
    PreviouslyDeniedPermissions PreviouslyDenied,
    ItemState State
)
{
    /// <summary>The outbox's progress on it. None for a lock nothing has had to retry.</summary>
    public OutboxRetry Retry { get; init; } = OutboxRetry.None;
}

public readonly record struct PreviouslyAllowedPermissions(long Permissions);

public readonly record struct PreviouslyDeniedPermissions(long Permissions);

/// <summary>
///     A channel lock to record: the order and the lock bits of @everyone's overwrite from before it. Can't fail. A
///     lock on a locked channel keeps the first lock's bits, which the insert takes from the row it replaces.
/// </summary>
public sealed record NewChannelLock(
    LockOrder Order,
    PreviouslyAllowedPermissions PreviouslyAllowed,
    PreviouslyDeniedPermissions PreviouslyDenied
);

/// <summary>
///     What a channel or thread lock is about to be. The set time is held as Postgres stores it, to the microsecond:
///     it's part of the lock's key.
/// </summary>
public sealed record LockOrder
{
    public LockOrder(
        GuildId guild,
        ChannelId channel,
        ModeratorId setBy,
        DateTimeOffset setAt,
        ModerationDuration duration,
        Option<ModerationReason> reason
    )
    {
        this.Guild = guild;
        this.Channel = channel;
        this.SetBy = setBy;
        this.SetAt = StoredTime.Of(setAt);
        this.Duration = duration;
        this.Reason = reason;
    }

    public GuildId Guild { get; }
    public ChannelId Channel { get; }
    public ModeratorId SetBy { get; }
    public DateTimeOffset SetAt { get; }
    public ModerationDuration Duration { get; }
    public Option<ModerationReason> Reason { get; }

    /// <summary>The set time plus the duration, so it can't come before the set time.</summary>
    public DateTimeOffset EndTime => this.SetAt + this.Duration.Value;
}
