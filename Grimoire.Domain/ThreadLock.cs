// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Domain;

/// <summary>
///     A stored thread lock: one row per lock, which moves through <see cref="ItemState" />. Its key is the thread
///     and the time it was set.
/// </summary>
public sealed record ThreadLock(
    GuildId Guild,
    ChannelId Channel,
    Option<ModerationReason> Reason,
    ModeratorId SetBy,
    DateTimeOffset SetAt,
    DateTimeOffset EndTime,
    ItemState State
)
{
    /// <summary>
    ///     Never retried; an Expired lock's failure says its thread was deleted. None otherwise.
    /// </summary>
    public OutboxRetry Retry { get; init; } = OutboxRetry.None;
}

/// <summary>
///     A thread lock to record. It's recorded Active: nothing is sent to Discord, the bot enforces it from the commit.
///     Can't fail.
/// </summary>
public sealed record NewThreadLock(LockOrder Order);
