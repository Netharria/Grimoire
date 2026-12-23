// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Workers;
using LanguageExt;

namespace Grimoire.Features.Shared.Compaction;

/// <summary>
///     A fold whose totals didn't match: its transaction was rolled back. <paramref name="what" /> names the log and
///     <paramref name="keys" /> what its keys are, such as "member".
/// </summary>
public sealed class CompactionMismatchException(
    string what,
    string keys,
    CompactionCheck.Mismatched check
)
    : Exception(
        $"{what} compaction changed the totals of {check.Keys} {keys}(s) by {check.Difference} in all; "
            + "the batch was rolled back."
    )
{
    public CompactionCheck.Mismatched Check { get; } = check;
}

/// <summary>Whether a fold kept every key's total.</summary>
public closed record CompactionCheck
{
    /// <summary>Matched when every key has the same total in both reads, and no key is in only one.</summary>
    [Pure]
    public static CompactionCheck Of<K>(HashMap<K, long> before, HashMap<K, long> after)
    {
        var differing = toSeq(before.Keys.Concat(after.Keys).Distinct())
            .Filter(key => before.Find(key) != after.Find(key))
            .Map(key => after.Find(key).IfNone(0) - before.Find(key).IfNone(0));

        return differing.IsEmpty
            ? new Matched(before.Count)
            : new Mismatched(
                differing.Count,
                differing.Fold(0L, (sum, difference) => sum + difference)
            );
    }

    public sealed record Matched(int Keys) : CompactionCheck;

    /// <param name="Keys">How many keys' totals differ, or are missing from one read.</param>
    /// <param name="Difference">The sum of after minus before over those keys.</param>
    public sealed record Mismatched(int Keys, long Difference) : CompactionCheck;

    /// <summary>This case as a <see cref="CompactionCheck" />.</summary>
    public CompactionCheck As() => this;
}

/// <summary>Where a daily compaction stands between ticks: idle since its last run, or folding one batch per tick.</summary>
public closed record CompactionState
{
    public static CompactionState Initial => new Idle(None);

    /// <summary>
    ///     The run this tick works on: the one under way, or a new one when a run is due, folding entries older than
    ///     <paramref name="kept" /> before <paramref name="now" />; None when nothing is due. Pure.
    /// </summary>
    [Pure]
    public Option<Running> Current(DateTimeOffset now, TimeSpan every, TimeSpan kept) =>
        this switch
        {
            Running running => running,
            Idle idle when IntervalSchedule.IsDue(idle.LastRun, now, every) => new Running(
                now - kept,
                now
            ),
            Idle => None,
        };

    /// <summary>After one batch of <paramref name="run" />: still running while it folded anything, else idle. Pure.</summary>
    [Pure]
    public static CompactionState After(Running run, int folded) =>
        folded == 0 ? new Idle(Some(run.Started)) : run;

    /// <summary>No run under way; the last finished run started at <see cref="LastRun" />.</summary>
    public sealed record Idle(Option<DateTimeOffset> LastRun) : CompactionState;

    /// <summary>A run under way since <see cref="Started" />, folding entries older than <see cref="Cutoff" />.</summary>
    public sealed record Running(DateTimeOffset Cutoff, DateTimeOffset Started) : CompactionState;

    /// <summary>This case as a <see cref="CompactionState" />.</summary>
    public CompactionState As() => this;
}
