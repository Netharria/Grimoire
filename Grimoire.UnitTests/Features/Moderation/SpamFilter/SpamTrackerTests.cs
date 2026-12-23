// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Collections.Concurrent;
using Grimoire.Features.Moderation.SpamFilter;

namespace Grimoire.UnitTests.Features.Moderation.SpamFilter;

/// <summary>The live tracker, which is in memory and needs no fakes.</summary>
public sealed class LiveSpamTrackerIOTests
{
    private static readonly DateTimeOffset _start = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly SpamKey _member = new(new GuildId(1), new UserId(5));

    private static MessageFacts Empty(long id, double secondsIn = 0) =>
        new(new MessageId((ulong)id), _start.AddSeconds(secondsIn), 0, 0, 0, false, 0, 0);

    private static SpamVerdict Score(LiveSpamTrackerIO tracker, SpamKey key, MessageFacts facts) =>
        tracker.Score(key, facts).Run();

    /// <summary>Five quick messages in each of two guilds are 50 points in each, not 100 in one.</summary>
    [Fact]
    public void Points_AreKeptPerGuildAndMember()
    {
        var tracker = new LiveSpamTrackerIO();
        var otherGuild = _member with { Guild = new GuildId(2) };

        var verdicts = Enumerable
            .Range(1, 5)
            .SelectMany(id =>
                new[]
                {
                    Score(tracker, _member, Empty(id)),
                    Score(tracker, otherGuild, Empty(100 + id)),
                }
            )
            .ToList();

        verdicts.ShouldAllBe(verdict => verdict is SpamVerdict.Clean);
        tracker.Tracked.ShouldBe(2);
    }

    /// <summary>A new tracker (a restart) knows nothing.</summary>
    [Fact]
    public void ANewTracker_StartsFromNothing()
    {
        var before = new LiveSpamTrackerIO();
        foreach (var id in Enumerable.Range(1, 5))
            Score(before, _member, Empty(id));

        var after = new LiveSpamTrackerIO();
        Enumerable
            .Range(6, 5)
            .Select(id => Score(after, _member, Empty(id)))
            .ShouldAllBe(verdict => verdict is SpamVerdict.Clean);
    }

    /// <summary>A burst handled on many threads at once still gets exactly one verdict.</summary>
    [Fact]
    public void AConcurrentBurst_GetsOneVerdict()
    {
        var tracker = new LiveSpamTrackerIO();
        var verdicts = new ConcurrentBag<SpamVerdict>();

        Parallel.For(1, 10, id => verdicts.Add(Score(tracker, _member, Empty(id))));

        verdicts.Count(verdict => verdict is SpamVerdict.Spam).ShouldBe(1);
    }

    [Fact]
    public void ThePrune_ForgetsIdleMembers_AtMostOnceAMinute()
    {
        var tracker = new LiveSpamTrackerIO();
        Score(tracker, _member, Empty(1));
        Score(tracker, _member with { User = new UserId(6) }, Empty(2, 50));

        tracker.Tracked.ShouldBe(
            2,
            "the first message set the prune clock, so no prune ran a minute early"
        );

        Score(tracker, _member with { User = new UserId(7) }, Empty(3, 61));

        tracker.Tracked.ShouldBe(
            2,
            "the first member was idle for over 30 seconds; the second wasn't"
        );
    }

    /// <summary>Exactly a minute after the last prune prunes again; exactly 30 seconds idle is forgotten.</summary>
    [Fact]
    public void Pruned_AtTheBoundaries()
    {
        var states = HashMap(
            (_member, new SpamState(0, new MessageId(1), 0, _start)),
            (
                _member with
                {
                    User = new UserId(6),
                },
                new SpamState(0, new MessageId(2), 0, _start.AddSeconds(31))
            )
        );
        var tracked = new LiveSpamTrackerIO.TrackedStates(states, _start);

        LiveSpamTrackerIO.Pruned(tracked, _start.AddSeconds(59)).ShouldBeSameAs(tracked);
        var pruned = LiveSpamTrackerIO.Pruned(tracked, _start.AddSeconds(60));
        pruned.States.Keys.ShouldBe(
            [_member with { User = new UserId(6) }],
            "the first was idle exactly 60 seconds; the second 29"
        );
        LiveSpamTrackerIO
            .Pruned(tracked, _start.AddSeconds(61))
            .States.IsEmpty.ShouldBeTrue("by then the second has been idle exactly 30 seconds too");
    }

    [Fact]
    public void Pruned_KeepsWhatIsntIdle()
    {
        var states = HashMap(
            (_member, new SpamState(0, new MessageId(1), 0, _start)),
            (
                _member with
                {
                    User = new UserId(6),
                },
                new SpamState(0, new MessageId(2), 0, _start.AddSeconds(40))
            )
        );

        var pruned = LiveSpamTrackerIO.Pruned(
            new LiveSpamTrackerIO.TrackedStates(states, DateTimeOffset.MinValue),
            _start.AddSeconds(60)
        );

        pruned.States.Keys.ShouldBe([_member with { User = new UserId(6) }]);
        pruned.PrunedAt.ShouldBe(_start.AddSeconds(60));
    }
}
