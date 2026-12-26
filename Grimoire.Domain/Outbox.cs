// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using JetBrains.Annotations;

namespace Grimoire.Domain;

/// <summary>
///     How the outbox's work on an item is going: the tries used in its current phase (applying it, or lifting
///     it), when it may next be tried, and what last went wrong. Reset when the item becomes Active. On an Expired item a
///     failure means the expiry gave up: it couldn't do its work.
/// </summary>
public sealed record OutboxRetry(
    int Attempts,
    Option<DateTimeOffset> NextAttempt,
    Option<ItemFailure> LastFailure
)
{
    public static OutboxRetry None { get; } =
        new(0, Option<DateTimeOffset>.None, Option<ItemFailure>.None);
}

/// <summary>
///     Why the outbox couldn't do a mute's or lock's work. Stored as its name in <c>LastFailure</c>. An outage is never
///     one: it doesn't use up a try.
/// </summary>
public enum ItemFailure
{
    /// <summary>The member left (for a lock: the channel was deleted).</summary>
    TargetGone,

    /// <summary>Neither the recorded nor the configured mute role exists.</summary>
    RoleGone,

    /// <summary>Discord said 403: a missing permission, or the role order.</summary>
    Refused,

    /// <summary>Anything else that isn't an outage. Also alerted.</summary>
    Defect,

    /// <summary>The bot wasn't in the server when the item ended, so its role or overwrite was never taken off.</summary>
    BotRemoved,
}

/// <summary>Which errors use up an outbox try, and as what. Pure.</summary>
public static class ItemFailures
{
    /// <summary>
    ///     The stored failure for an error that uses up a try. None for an outage, which doesn't. A 404 is the
    ///     target gone (a member who left, a deleted channel); a 403 a refusal; anything else a defect.
    /// </summary>
    [Pure]
    public static Option<ItemFailure> Of(Error error) =>
        error switch
        {
            Unavailable => None,
            Forbidden => ItemFailure.Refused,
            NotFound => ItemFailure.TargetGone,
            _ => ItemFailure.Defect,
        };
}

/// <summary>When the outbox tries an item again. Pure.</summary>
public static class OutboxSchedule
{
    /// <summary>
    ///     The lease a command holds on the item it just recorded: the processor leaves the first try to it.
    /// </summary>
    public static readonly TimeSpan Lease = TimeSpan.FromSeconds(30);

    /// <summary>How long an absent member's Pending mute waits before the processor looks again.</summary>
    public static readonly TimeSpan ParkFor = TimeSpan.FromHours(1);

    /// <summary>After the first, second and third failure: 1, 4 and 10 minutes, so about 1, 5 and 15 minutes in all.</summary>
    private static readonly TimeSpan[] _delays =
    [
        TimeSpan.FromMinutes(1),
        TimeSpan.FromMinutes(4),
        TimeSpan.FromMinutes(10),
    ];

    /// <summary>
    ///     After the <paramref name="failures" />-th failed lift (counting this one): 1, 4 and 10 minutes later, then
    ///     None, which means give up.
    /// </summary>
    [Pure]
    public static Option<DateTimeOffset> NextLift(int failures, DateTimeOffset now) =>
        failures >= 1 && failures <= _delays.Length ? Some(now + _delays[failures - 1]) : None;

    /// <summary>
    ///     After the <paramref name="failures" />-th failed apply: 1, 4 and 10 minutes, then every hour. Never past the
    ///     end, where the mute expires instead.
    /// </summary>
    [Pure]
    public static DateTimeOffset NextApply(int failures, DateTimeOffset now, DateTimeOffset end)
    {
        var next =
            now + (failures >= 1 && failures <= _delays.Length ? _delays[failures - 1] : ParkFor);
        return next < end ? next : end;
    }

    /// <summary>An absent member's Pending mute: look again in an hour, or at the end if that's sooner.</summary>
    [Pure]
    public static DateTimeOffset Parked(DateTimeOffset now, DateTimeOffset end) =>
        now + ParkFor < end ? now + ParkFor : end;
}
