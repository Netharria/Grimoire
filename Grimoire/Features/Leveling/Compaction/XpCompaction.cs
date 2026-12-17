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

/// <summary>
///     The XP compaction worker. Every hour it checks whether a day has passed since its last successful run (or it
///     hasn't run since startup), and if so folds earned entries older than <see cref="Kept" />.
/// </summary>
internal sealed class XpCompaction(GrimoireEnv env) : EffectBackgroundService(env, TimeSpan.FromHours(1))
{
    /// <summary>How long earned entries stay one row each.</summary>
    public static readonly TimeSpan Kept = TimeSpan.FromDays(30);

    /// <summary>How often compaction runs after the first.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromDays(1);

    private readonly Atom<Option<DateTimeOffset>> _lastRun = Atom(Option<DateTimeOffset>.None);

    protected override Eff<GrimoireRuntime, Unit> Tick() =>
        from now in Clock<GrimoireRuntime>.UtcNow
        from _ in Effect.When(IntervalSchedule.IsDue(this._lastRun.Value, now, Every), Compact(now))
        select unit;

    /// <summary>The run as one item; the time is kept only when it succeeds.</summary>
    private Eff<GrimoireRuntime, Unit> Compact(DateTimeOffset now) =>
        Items.Item("xp ledger",
            from _ in CompactXp<GrimoireRuntime>.Run(now - Kept)
            from __ in Ran(now)
            select unit);

    private Eff<GrimoireRuntime, Unit> Ran(DateTimeOffset at) =>
        Eff<GrimoireRuntime, Unit>.Lift(() =>
        {
            this._lastRun.Swap(_ => Some(at));
            return unit;
        });
}
