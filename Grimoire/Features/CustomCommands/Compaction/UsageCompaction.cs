// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Compaction;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Workers;
using LanguageExt;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.CustomCommands.Compaction;

/// <summary>
///     The command usage compaction worker. Each minute it folds one batch of the run under way; when none is, it
///     starts one if a day has passed since the last finished run (or none has finished since startup), folding uses
///     older than <see cref="Kept" />. A batch that folds nothing ends the run.
/// </summary>
internal sealed class UsageCompaction(GrimoireEnv env) : EffectBackgroundService(env, TimeSpan.FromMinutes(1))
{
    /// <summary>How long uses stay one row each: longer than any count that reads them by date.</summary>
    public static readonly TimeSpan Kept = TimeSpan.FromDays(366);

    /// <summary>How often compaction runs after the first.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromDays(1);

    private readonly Atom<CompactionState> _state = Atom(CompactionState.Initial);

    protected override Eff<GrimoireRuntime, Unit> Tick() =>
        from now in Clock<GrimoireRuntime>.UtcNow
        from _ in Effect.ForSome(this._state.Value.Current(now, Every, Kept), Batch)
        select unit;

    /// <summary>One batch as the tick's item; the state moves only when the batch succeeds.</summary>
    private Eff<GrimoireRuntime, Unit> Batch(CompactionState.Running run) =>
        Items.Item("command usage",
            from folded in CompactUsage<GrimoireRuntime>.Batch(run.Cutoff)
            from _ in Moved(CompactionState.After(run, folded))
            select unit);

    private Eff<GrimoireRuntime, Unit> Moved(CompactionState next) =>
        Eff<GrimoireRuntime, Unit>.Lift(() =>
        {
            this._state.Swap(_ => next);
            return unit;
        });
}
