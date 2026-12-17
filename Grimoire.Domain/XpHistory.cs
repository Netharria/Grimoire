// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using JetBrains.Annotations;

namespace Grimoire.Domain;

/// <summary>A non-zero positive XP amount. Used for Earned, Awarded, and Migrated entries.</summary>
public readonly record struct PositiveXpAmount
{
    private PositiveXpAmount(long value)
    {
        Value = value;
    }

    public long Value { get; }

    /// <summary>Wraps a stored value without validating it.</summary>
    internal static PositiveXpAmount FromDatabase(long value) => new(value);

    public static Validation<Error, PositiveXpAmount> Create(long value)
        => value > 0
            ? Success<Error, PositiveXpAmount>(new PositiveXpAmount(value))
            : new Invalid("XP amount must be greater than zero.");

    public override string ToString() => Value.ToString();
}

/// <summary>A non-zero negative XP amount. Used for Reclaimed entries.</summary>
public readonly record struct NegativeXpAmount
{
    private NegativeXpAmount(long value)
    {
        Value = value;
    }

    public long Value { get; }

    /// <summary>Wraps a stored value without validating it.</summary>
    internal static NegativeXpAmount FromDatabase(long value) => new(value);

    public static Validation<Error, NegativeXpAmount> Create(long value)
        => value < 0
            ? Success<Error, NegativeXpAmount>(new NegativeXpAmount(value))
            : new Invalid("XP amount must be less than zero.");

    public override string ToString() => Value.ToString();
}

[UsedImplicitly]
public abstract record XpHistoryEntry
{
    /// <summary>When the entry was recorded.</summary>
    public required DateTimeOffset At { get; init; }
    public required UserId UserId { get; init; }
    public required GuildId GuildId { get; init; }

    /// <summary>
    ///     Raw XP value from the database column. Use the typed <c>Xp</c> property on the
    ///     concrete subtype when possible; use this for EF Core aggregate queries across all subtypes.
    /// </summary>
    public long RawXp { get; internal init; }
}

/// <summary>XP earned organically by the user through activity.</summary>
[UsedImplicitly]
public sealed record EarnedXp : XpHistoryEntry
{
    public PositiveXpAmount Xp => PositiveXpAmount.FromDatabase(RawXp);

    public static EarnedXp Create(PositiveXpAmount xp, UserId userId, GuildId guildId, DateTimeOffset at)
        => new() { RawXp = xp.Value, UserId = userId, GuildId = guildId, At = at };
}

/// <summary>XP awarded to the user by a moderator.</summary>
[UsedImplicitly]
public sealed record AwardedXp : XpHistoryEntry
{
    public PositiveXpAmount Xp => PositiveXpAmount.FromDatabase(RawXp);
    public required ModeratorId AwarderId { get; init; }

    public static AwardedXp Create(
        PositiveXpAmount xp, ModeratorId awarderId, UserId userId, GuildId guildId, DateTimeOffset at)
        => new()
        {
            RawXp = xp.Value,
            AwarderId = awarderId,
            UserId = userId,
            GuildId = guildId,
            At = at
        };
}

/// <summary>XP reclaimed from the user by a moderator. Xp value is negative.</summary>
[UsedImplicitly]
public sealed record ReclaimedXp : XpHistoryEntry
{
    public NegativeXpAmount Xp => NegativeXpAmount.FromDatabase(RawXp);

    /// <summary>Who took the XP, or <c>null</c> on a stored row that didn't record one.</summary>
    public ModeratorId? ModeratorId { get; init; }

    public static ReclaimedXp Create(
        NegativeXpAmount xp, ModeratorId moderatorId, UserId userId, GuildId guildId, DateTimeOffset at)
        => new()
        {
            RawXp = xp.Value,
            ModeratorId = moderatorId,
            UserId = userId,
            GuildId = guildId,
            At = at
        };
}

/// <summary>
///     XP carried over from the previous bot's database. Read only: there is no factory, and EF Core materialises
///     these directly from the database.
/// </summary>
[UsedImplicitly]
public sealed record MigratedXp : XpHistoryEntry
{
    public PositiveXpAmount Xp => PositiveXpAmount.FromDatabase(RawXp);
}

/// <summary>A member's earned entries older than the compaction cutoff, folded into one. Written only by SQL.</summary>
[UsedImplicitly]
public sealed record CompactedXp : XpHistoryEntry
{
    public PositiveXpAmount Xp => PositiveXpAmount.FromDatabase(RawXp);
}
