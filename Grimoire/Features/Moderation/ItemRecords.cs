// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain;
using LanguageExt;

namespace Grimoire.Features.Moderation;

/// <summary>
///     What the three state tables' Dapper records share (TD-1, specs 3.4 and 3.5): the state from its columns, and
///     the outbox's retry columns. Pure. The check constraints guarantee each state's fields, so a missing one is an
///     invariant violation, not an input error.
/// </summary>
public static class ItemRecords
{
    [Pure]
    public static ItemState State(string state, DateTimeOffset? activatedAt, DateTimeOffset? endedAt, long? removedBy,
        string? removeReason, string table) => state switch
    {
        nameof(ItemState.Pending) => new ItemState.Pending(),
        nameof(ItemState.Active) => new ItemState.Active(Required(activatedAt, table)),
        nameof(ItemState.Expired) => new ItemState.Expired(Required(endedAt, table)),
        nameof(ItemState.Removed) => new ItemState.Removed(Required(endedAt, table),
            new ModeratorId(unchecked((ulong)Required(removedBy, table))), Reason(removeReason)),
        _ => throw new InvariantViolationException($"A stored row of {table} has an unknown state, {state}.")
    };

    [Pure]
    public static OutboxRetry Retry(int attempts, DateTimeOffset? nextAttemptAt, string? lastFailure) =>
        new(attempts, Optional(nextAttemptAt), Optional(lastFailure).Map(Enum.Parse<ItemFailure>));

    /// <summary>Stored by a check that already passed, so a failure here can't happen; it reads as no reason.</summary>
    [Pure]
    public static ModerationReason? Reason(string? stored) =>
        ModerationReason.CreateIfNotBlank(stored).ToFin()
            .Match(Succ: reason => reason.ToNullable(), Fail: _ => null);

    private static T Required<T>(T? value, string table) where T : struct =>
        value ?? throw new InvariantViolationException($"A stored row of {table} is missing a field its state requires.");
}
