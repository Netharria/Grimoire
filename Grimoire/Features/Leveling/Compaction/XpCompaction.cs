// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Workers;
using LanguageExt;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Leveling.Compaction;

/// <summary>Where the XP compaction stands between ticks.</summary>
public abstract record CompactionState
{
    private CompactionState()
    {
    }

    public static CompactionState Initial => new Idle(None);

    /// <summary>
    ///     The run this tick works on: the one under way, or a new one when a run is due, folding entries older than
    ///     <paramref name="kept" /> before <paramref name="now" />; None when nothing is due. Pure.
    /// </summary>
    [Pure]
    public Option<Running> Current(DateTimeOffset now, TimeSpan every, TimeSpan kept) => this switch
    {
        Running running => running,
        Idle idle when IntervalSchedule.IsDue(idle.LastRun, now, every) => new Running(now - kept, now),
        _ => None
    };

    /// <summary>After one batch of <paramref name="run" />: still running while it folded anyone, else idle. Pure.</summary>
    [Pure]
    public static CompactionState After(Running run, int folded) =>
        folded == 0 ? new Idle(Some(run.Started)) : run;

    /// <summary>No run under way; the last finished run started at <see cref="LastRun" />.</summary>
    public sealed record Idle(Option<DateTimeOffset> LastRun) : CompactionState;

    /// <summary>A run under way since <see cref="Started" />, folding entries older than <see cref="Cutoff" />.</summary>
    public sealed record Running(DateTimeOffset Cutoff, DateTimeOffset Started) : CompactionState;
}

/// <summary>
///     The XP compaction worker. Each minute it folds one batch of the run under way; when none is, it starts one if a
///     day has passed since the last finished run (or none has finished since startup), folding earned entries older
///     than <see cref="Kept" />. A batch that folds nobody ends the run.
/// </summary>
internal sealed class XpCompaction(GrimoireEnv env) : EffectBackgroundService(env, TimeSpan.FromMinutes(1))
{
    /// <summary>How long earned entries stay one row each.</summary>
    public static readonly TimeSpan Kept = TimeSpan.FromDays(30);

    /// <summary>How often compaction runs after the first.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromDays(1);

    private readonly Atom<CompactionState> _state = Atom(CompactionState.Initial);

    protected override Eff<GrimoireRuntime, Unit> Tick() =>
        from now in Clock<GrimoireRuntime>.UtcNow
        from _ in Effect.ForSome(this._state.Value.Current(now, Every, Kept), Batch)
        select unit;

    /// <summary>One batch as the tick's item; the state moves only when the batch succeeds.</summary>
    private Eff<GrimoireRuntime, Unit> Batch(CompactionState.Running run) =>
        Items.Item("xp ledger",
            from folded in CompactXp<GrimoireRuntime>.Batch(run.Cutoff)
            from _ in Moved(CompactionState.After(run, folded))
            select unit);

    private Eff<GrimoireRuntime, Unit> Moved(CompactionState next) =>
        Eff<GrimoireRuntime, Unit>.Lift(() =>
        {
            this._state.Swap(_ => next);
            return unit;
        });
}
