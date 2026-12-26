// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using JetBrains.Annotations;

namespace Grimoire.Domain;

/// <summary>Where a sin stands now. Computed, never stored: a change to the window moves it.</summary>
public closed record SinStanding
{
    /// <summary>Whether it counts: only an active sin does.</summary>
    public bool Counts => this is Active;

    /// <summary>The one rule for a sin's standing. A pardon wins over a lapse.</summary>
    [Pure]
    public static SinStanding Of(Sin sin, AutoPardonWindow window, DateTimeOffset now) =>
        sin.Pardon.Match(
            pardon => new Pardoned(pardon.By, pardon.At, pardon.Reason).As(),
            () =>
                window.Covers(sin.At, now)
                    ? _activeStanding
                    : new Lapsed(window.LapsesAt(sin.At)).As()
        );

    /// <summary>The one <see cref="Active" /> standing.</summary>
    private static readonly SinStanding _activeStanding = new Active();

    /// <summary>Counts: inside the window and not pardoned.</summary>
    public sealed record Active : SinStanding;

    /// <summary>Out of the auto-pardon window since <paramref name="At" />: the sin's time plus the window.</summary>
    public sealed record Lapsed(DateTimeOffset At) : SinStanding;

    /// <summary>Pardoned by a moderator: the first pardon's moderator and time, the newest reason.</summary>
    public sealed record Pardoned(
        ModeratorId By,
        DateTimeOffset At,
        Option<ModerationReason> Reason
    ) : SinStanding;

    /// <summary>This case as a <see cref="SinStanding" />.</summary>
    public SinStanding As() => this;
}

/// <summary>How long a sin counts. A guild with no setting gets <see cref="Default" />, about 30 years.</summary>
public readonly record struct AutoPardonWindow
{
    /// <summary>A window of at least a day and at most <see cref="MaxDays" />; <c>Invalid</c> otherwise.</summary>
    [Pure]
    public static Validation<Error, AutoPardonWindow> Create(TimeSpan length) =>
        length < TimeSpan.FromDays(1) ? new Invalid("Auto pardon must be at least a day.")
        : length > TimeSpan.FromDays(MaxDays) ? new Invalid(TooLong)
        : new AutoPardonWindow(length);

    /// <summary>The longest window a server may set, in days: 100 years.</summary>
    public const int MaxDays = 36_500;

    private AutoPardonWindow(TimeSpan length)
    {
        this.Length = length;
    }

    /// <summary>30 years: in practice, sins never lapse unless a guild sets a window.</summary>
    public static AutoPardonWindow Default { get; } = new(TimeSpan.FromDays(10_950));

    public TimeSpan Length { get; }

    public const string TooLong = "Auto pardon can't be longer than 100 years.";

    /// <summary>Wraps a stored window without checking today's limits.</summary>
    internal static AutoPardonWindow FromDatabase(TimeSpan length) => new(length);

    /// <summary>Inside the window at <paramref name="now" />: it lapses only once its time plus the window has come.</summary>
    [Pure]
    public bool Covers(DateTimeOffset at, DateTimeOffset now) => this.LapsesAt(at) > now;

    /// <summary>When a sin committed at <paramref name="at" /> stops counting.</summary>
    [Pure]
    public DateTimeOffset LapsesAt(DateTimeOffset at) => at + this.Length;
}

/// <summary>How many sins of each type. The callers choose which sins; this only counts.</summary>
public sealed record SinCounts(int Warns, int Mutes, int Bans, int Kicks)
{
    public static SinCounts Empty { get; } = new(0, 0, 0, 0);

    public bool IsEmpty => this == Empty;

    public int this[SinType type] =>
        type switch
        {
            SinType.Warn => this.Warns,
            SinType.Mute => this.Mutes,
            SinType.Ban => this.Bans,
            SinType.Kick => this.Kicks,
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
        };

    /// <summary>One per sin.</summary>
    [Pure]
    public static SinCounts Of(IEnumerable<SinType> types) =>
        types.Aggregate(Empty, (counts, type) => counts.Add(type, 1));

    /// <summary>From a <c>GROUP BY</c>: a count per type, a type at most once.</summary>
    [Pure]
    public static SinCounts Of(IEnumerable<(SinType Type, int Count)> grouped) =>
        grouped.Aggregate(Empty, (counts, group) => counts.Add(group.Type, group.Count));

    private SinCounts Add(SinType type, int count) =>
        type switch
        {
            SinType.Warn => this with { Warns = this.Warns + count },
            SinType.Mute => this with { Mutes = this.Mutes + count },
            SinType.Ban => this with { Bans = this.Bans + count },
            SinType.Kick => this with { Kicks = this.Kicks + count },
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
        };
}
