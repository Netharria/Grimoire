// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;

namespace Grimoire.Domain;

/// <summary>A member's level. Every member is at least level 1.</summary>
public readonly record struct Level : IComparable<Level>
{
    public static readonly Level One = new(1);

    private Level(int value)
    {
        Value = value;
    }

    public int Value { get; }

    public int CompareTo(Level other) => Value.CompareTo(other.Value);

    public static bool operator <(Level left, Level right) => left.Value < right.Value;
    public static bool operator >(Level left, Level right) => left.Value > right.Value;
    public static bool operator <=(Level left, Level right) => left.Value <= right.Value;
    public static bool operator >=(Level left, Level right) => left.Value >= right.Value;

    public static Validation<Error, Level> Create(int value)
        => value >= One.Value
            ? Success<Error, Level>(new Level(value))
            : new Invalid($"Level must be at least {One.Value}.");

    /// <summary>Wraps a stored or computed level without checking it.</summary>
    internal static Level FromDatabase(int value) => new(value);

    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>A member's XP total: the sum of their ledger, at least 0.</summary>
public readonly record struct XpTotal
{
    public static readonly XpTotal Zero = new(0);

    private XpTotal(long value)
    {
        Value = value;
    }

    public long Value { get; }

    /// <summary>The total for a ledger's sum. A negative sum is 0.</summary>
    public static XpTotal FromSum(long sum) => new(Math.Max(sum, 0));

    /// <summary>The total after a gain, at most <see cref="long.MaxValue" />.</summary>
    public static XpTotal operator +(XpTotal total, PositiveXpAmount gain)
        => new(total.Value > long.MaxValue - gain.Value ? long.MaxValue : total.Value + gain.Value);

    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>An XP ledger row as stored: its type, its signed amount and the moderator column.</summary>
public sealed record XpRow(string Type, long Xp, ModeratorId? AwarderId);

/// <summary>One entry of a member's XP ledger. The amount's type carries its sign.</summary>
public abstract record XpEntry
{
    private XpEntry(GuildId guild, UserId user, DateTimeOffset at)
    {
        Guild = guild;
        User = user;
        At = at;
    }

    public GuildId Guild { get; }
    public UserId User { get; }

    /// <summary>When the entry was recorded.</summary>
    public DateTimeOffset At { get; }

    /// <summary>The stored row: the type, the signed amount and who did it.</summary>
    public abstract XpRow Row { get; }

    /// <summary>XP earned by a message.</summary>
    public sealed record Earned(GuildId Guild, UserId User, DateTimeOffset At, PositiveXpAmount Amount)
        : XpEntry(Guild, User, At)
    {
        public const string Type = "Earned";
        public override XpRow Row => new(Type, Amount.Value, null);
    }

    /// <summary>XP a moderator gave.</summary>
    public sealed record Awarded(GuildId Guild, UserId User, DateTimeOffset At, PositiveXpAmount Amount, ModeratorId By)
        : XpEntry(Guild, User, At)
    {
        public const string Type = "Awarded";
        public override XpRow Row => new(Type, Amount.Value, By);
    }

    /// <summary>XP taken away. A stored reclaim with no moderator is the system's.</summary>
    public sealed record Reclaimed(
        GuildId Guild,
        UserId User,
        DateTimeOffset At,
        NegativeXpAmount Amount,
        ModerationActor By) : XpEntry(Guild, User, At)
    {
        public const string Type = "Reclaimed";

        public override XpRow Row => new(Type, Amount.Value,
            By is ModerationActor.Moderator moderator ? moderator.Id : null);
    }

    /// <summary>XP carried over from Anubis, the previous bot. Never written.</summary>
    public sealed record Migrated(GuildId Guild, UserId User, DateTimeOffset At, PositiveXpAmount Amount)
        : XpEntry(Guild, User, At)
    {
        public const string Type = "Migrated";
        public override XpRow Row => new(Type, Amount.Value, null);
    }

    /// <summary>A member's earned entries older than the compaction cutoff, folded into one.</summary>
    public sealed record EarnedCompacted(GuildId Guild, UserId User, DateTimeOffset At, PositiveXpAmount Amount)
        : XpEntry(Guild, User, At)
    {
        public const string Type = "EarnedCompacted";
        public override XpRow Row => new(Type, Amount.Value, null);
    }
}
