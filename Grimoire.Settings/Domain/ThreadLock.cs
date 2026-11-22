// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Settings.Domain;

/// <summary>
///     A stored thread lock: one row per lock, which moves through <see cref="ItemState" /> (TD-1, spec 2.2). Its key
///     is the thread and the time it was set.
/// </summary>
public sealed record ThreadLock(
    GuildId GuildId,
    ChannelId ChannelId,
    ModerationReason? Reason,
    ModeratorId ModeratorId,
    DateTimeOffset SetAt,
    DateTimeOffset EndTime,
    ItemState State)
{
    /// <summary>
    ///     Never retried; an Expired lock's failure says its thread was deleted (spec 3.5, OQ-8). None otherwise.
    /// </summary>
    public OutboxRetry Retry { get; init; } = OutboxRetry.None;

    public bool InForce => this.State.InForce;

    public Fin<ThreadLock> Activate(DateTimeOffset at)
        => this.State.Activate(at).Map(state => this with { State = state });

    public Fin<ThreadLock> Expire(DateTimeOffset at)
        => this.State.Expire(at).Map(state => this with { State = state });

    public Fin<ThreadLock> Remove(ModeratorId by, ModerationReason? reason, DateTimeOffset at)
        => this.State.Remove(by, reason, at).Map(state => this with { State = state });
}

/// <summary>
///     A thread lock to record. It's recorded Active: nothing is sent to Discord, the bot enforces it from the commit
///     (spec 3.5, OQ-1). Can't fail (TD-5).
/// </summary>
public sealed record NewThreadLock(LockOrder Order);
