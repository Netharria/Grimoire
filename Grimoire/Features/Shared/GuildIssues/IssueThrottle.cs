// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Shared.GuildIssues;

/// <summary>The issue throttle, as effects.</summary>
public static class IssueThrottles<RT>
    where RT : Has<Eff<RT>, IIssueThrottleIO>
{
    public static Eff<RT, IssueClaim> Claim(GuildId guild, string code, DateTimeOffset now) =>
        Trait.Bind(throttle => throttle.Claim(guild, code, now));

    private static Eff<RT, IIssueThrottleIO> Trait => Has<Eff<RT>, RT, IIssueThrottleIO>.ask.As();

    public static Eff<RT, Unit> Shown(GuildId guild, string code, DateTimeOffset now) =>
        Trait.Bind(throttle => throttle.Shown(guild, code, now));

    public static Eff<RT, Unit> Release(GuildId guild, string code) =>
        Trait.Bind(throttle => throttle.Release(guild, code));
}

/// <summary>The issue throttle, in memory.</summary>
public interface IIssueThrottleIO
{
    IO<IssueClaim> Claim(GuildId guild, string code, DateTimeOffset now);
    IO<Unit> Shown(GuildId guild, string code, DateTimeOffset now);
    IO<Unit> Release(GuildId guild, string code);
}

public sealed class LiveIssueThrottleIO : IIssueThrottleIO
{
    private readonly Atom<IssueThrottle> _throttle = Atom(IssueThrottle.Empty);

    public IO<IssueClaim> Claim(GuildId guild, string code, DateTimeOffset now) =>
        IO.lift(() =>
        {
            IssueClaim claim = new IssueClaim.Hold();
            this._throttle.Swap(throttle =>
            {
                (var next, claim) = throttle.Claim(guild, code, now);
                return next;
            });
            return claim;
        });

    public IO<Unit> Shown(GuildId guild, string code, DateTimeOffset now) =>
        IO.lift(() =>
        {
            this._throttle.Swap(throttle => throttle.Shown(guild, code, now));
            return unit;
        });

    public IO<Unit> Release(GuildId guild, string code) =>
        IO.lift(() =>
        {
            this._throttle.Swap(throttle => throttle.Release(guild, code));
            return unit;
        });
}

/// <summary>
///     Each guild's problems as posted to its moderation log: each at most once a day. A claim marks a post in flight,
///     which holds every other report of the problem until it's shown or released. Immutable.
/// </summary>
public sealed record IssueThrottle(HashMap<(GuildId Guild, string Code), IssueShown> Entries)
{
    public const int PruneThreshold = 1000;
    public static readonly TimeSpan Window = TimeSpan.FromDays(1);

    public static IssueThrottle Empty { get; } = new(HashMap<(GuildId, string), IssueShown>());

    /// <summary>
    ///     Post when the problem wasn't shown in the last day and no post of it is in flight, claiming it; otherwise
    ///     hold, counting one more repeat.
    /// </summary>
    [Pure]
    public (IssueThrottle Throttle, IssueClaim Claim) Claim(
        GuildId guild,
        string code,
        DateTimeOffset now
    )
    {
        var key = (guild, code);
        var entry = this.Entries.Find(key).IfNone(new IssueShown(None, 0, false));
        var held = entry.Posting || entry.LastShown.Exists(shown => now - shown < Window);
        return held
            ? (
                new IssueThrottle(
                    this.Entries.AddOrUpdate(key, entry with { Repeats = entry.Repeats + 1 })
                ),
                new IssueClaim.Hold()
            )
            : (
                new IssueThrottle(this.Entries.AddOrUpdate(key, entry with { Posting = true })),
                new IssueClaim.Post(entry.Repeats)
            );
    }

    /// <summary>The claimed post went out: its day starts and its repeats are shown. Past 1,000, idle ones go.</summary>
    [Pure]
    public IssueThrottle Shown(GuildId guild, string code, DateTimeOffset now)
    {
        var kept =
            this.Entries.Count >= PruneThreshold
                ? this.Entries.Filter(entry =>
                    entry.Posting || entry.LastShown.Exists(shown => now - shown < Window)
                )
                : this.Entries;
        return new IssueThrottle(kept.AddOrUpdate((guild, code), new IssueShown(now, 0, false)));
    }

    /// <summary>The claimed post didn't go out: the claim is given back, and the report counts as a repeat.</summary>
    [Pure]
    public IssueThrottle Release(GuildId guild, string code) =>
        new(
            this.Entries.Find((guild, code))
                .Match(
                    entry =>
                        this.Entries.SetItem(
                            (guild, code),
                            entry with
                            {
                                Posting = false,
                                Repeats = entry.Repeats + 1,
                            }
                        ),
                    () => this.Entries
                )
        );
}

/// <summary>When an issue was last posted, its repeats since, and whether a post of it is in flight.</summary>
public sealed record IssueShown(Option<DateTimeOffset> LastShown, int Repeats, bool Posting);

/// <summary>Whether a guild issue is posted now, and how many unposted repeats it reports.</summary>
public closed record IssueClaim
{
    public sealed record Post(int Repeats) : IssueClaim;

    public sealed record Hold : IssueClaim;

    /// <summary>This case as a <see cref="IssueClaim" />.</summary>
    public IssueClaim As() => this;
}
