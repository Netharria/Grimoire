// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Moderation.SpamFilter;

public static class SpamTracker<RT>
    where RT : Has<Eff<RT>, ISpamTrackerIO>
{
    public static Eff<RT, SpamVerdict> Score(SpamKey key, MessageFacts facts) =>
        Trait.Bind(tracker => tracker.Score(key, facts).As());

    private static Eff<RT, ISpamTrackerIO> Trait => Has<Eff<RT>, RT, ISpamTrackerIO>.ask.As();
}

/// <summary>
///     The spam filter's points: in memory only, so a restart forgets them. Never in a cache.
/// </summary>
public interface ISpamTrackerIO
{
    /// <summary>Scores the message against the member's state and stores the new state, atomically.</summary>
    IO<SpamVerdict> Score(SpamKey key, MessageFacts facts);
}

/// <summary>
///     The live tracker: one <see cref="Atom{A}" /> over every member's state, updated by the pure
///     <see cref="SpamScore.Next" />. <c>Swap</c> retries the function on a race, so two messages from one member
///     handled at once both count, and only one gets the verdict.
/// </summary>
public sealed class LiveSpamTrackerIO : ISpamTrackerIO
{
    /// <summary>
    ///     How long an entry stays idle before it's forgotten; by then it has decayed to 0 (60 points at 2 a second).
    /// </summary>
    public static readonly TimeSpan IdleFor = TimeSpan.FromSeconds(30);

    /// <summary>The least time between two prunes of the whole map.</summary>
    public static readonly TimeSpan PruneEvery = TimeSpan.FromMinutes(1);

    private readonly Atom<TrackedStates> _tracked = Atom(
        new TrackedStates(HashMap<SpamKey, SpamState>(), DateTimeOffset.MinValue)
    );

    /// <summary>How many members it holds points for, for the <c>grimoire.spam.tracked</c> gauge.</summary>
    public int Tracked => this._tracked.Value.States.Count;

    /// <inheritdoc />
    /// <remarks>
    ///     <c>Swap</c> may run the function more than once; the verdict of the run that's kept is returned.
    /// </remarks>
    public IO<SpamVerdict> Score(SpamKey key, MessageFacts facts) =>
        IO.lift(() =>
        {
            SpamVerdict verdict = new SpamVerdict.Clean();
            this._tracked.Swap(tracked =>
            {
                var (next, scored) = SpamScore.Next(tracked.States.Find(key), facts);
                verdict = scored;
                return Pruned(
                    tracked with
                    {
                        States = tracked.States.AddOrUpdate(key, next),
                    },
                    facts.SentAt
                );
            });
            return verdict;
        });

    /// <summary>Drops idle entries once <see cref="PruneEvery" /> has passed, by the messages' own time.</summary>
    [Pure]
    internal static TrackedStates Pruned(TrackedStates tracked, DateTimeOffset now) =>
        now - tracked.PrunedAt < PruneEvery
            ? tracked
            : new TrackedStates(tracked.States.Filter(state => now - state.At < IdleFor), now);

    internal sealed record TrackedStates(
        HashMap<SpamKey, SpamState> States,
        DateTimeOffset PrunedAt
    );
}

/// <summary>Points are kept per guild and member.</summary>
public readonly record struct SpamKey(GuildId Guild, UserId User);
