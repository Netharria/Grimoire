// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Moderation.SpamFilter;

/// <summary>Points are kept per guild and member (SPAM-32).</summary>
public readonly record struct SpamKey(GuildId Guild, UserId User);

/// <summary>
///     The spam filter's points (Q20, C6; spec 3.7, section 3.2): in memory only, so a restart forgets them (SPAM-33).
///     Not in any cache: <c>HybridCache</c> may hand back a copy, which would silently reset every member (SIN-11).
/// </summary>
public interface ISpamTrackerIO
{
    /// <summary>Scores the message against the member's state and stores the new state, atomically.</summary>
    IO<SpamVerdict> Score(SpamKey key, MessageFacts facts);
}

/// <summary>
///     The live tracker: one <see cref="Atom{A}" /> over every member's state, updated by the pure
///     <see cref="SpamScore.Next" />. <c>Swap</c> retries the function on a race, so two messages from one member
///     handled at once both count, and only one gets the verdict (KI-53).
/// </summary>
public sealed class LiveSpamTrackerIO : ISpamTrackerIO
{
    /// <summary>
    ///     An entry idle this long has decayed to 0 (60 points at 2 a second), so forgetting it changes no verdict
    ///     (section 2.3).
    /// </summary>
    public static readonly TimeSpan IdleFor = TimeSpan.FromSeconds(30);

    /// <summary>The prune walks the whole map, so it runs at most this often.</summary>
    public static readonly TimeSpan PruneEvery = TimeSpan.FromMinutes(1);

    private readonly Atom<TrackedStates> _tracked =
        Atom(new TrackedStates(HashMap<SpamKey, SpamState>(), DateTimeOffset.MinValue));

    /// <summary>How many members it holds points for, for the <c>grimoire.spam.tracked</c> gauge.</summary>
    public int Tracked => this._tracked.Value.States.Count;

    public IO<SpamVerdict> Score(SpamKey key, MessageFacts facts) =>
        IO.lift(() =>
        {
            // Swap may run the function more than once; the verdict of the run that's kept is the one returned.
            SpamVerdict verdict = new SpamVerdict.Clean();
            this._tracked.Swap(tracked =>
            {
                var (next, scored) = SpamScore.Next(tracked.States.Find(key), facts);
                verdict = scored;
                return Pruned(tracked with { States = tracked.States.AddOrUpdate(key, next) }, facts.SentAt);
            });
            return verdict;
        });

    /// <summary>Drops idle entries once <see cref="PruneEvery" /> has passed, by the messages' own time.</summary>
    [Pure]
    internal static TrackedStates Pruned(TrackedStates tracked, DateTimeOffset now) =>
        now - tracked.PrunedAt < PruneEvery
            ? tracked
            : new TrackedStates(tracked.States.Filter(state => now - state.At < IdleFor), now);

    internal sealed record TrackedStates(HashMap<SpamKey, SpamState> States, DateTimeOffset PrunedAt);
}

public static class SpamTracker<RT> where RT : Has<Eff<RT>, ISpamTrackerIO>
{
    private static Eff<RT, ISpamTrackerIO> Trait => Has<Eff<RT>, RT, ISpamTrackerIO>.ask.As();

    public static Eff<RT, SpamVerdict> Score(SpamKey key, MessageFacts facts) =>
        Trait.Bind(tracker => tracker.Score(key, facts).As());
}
