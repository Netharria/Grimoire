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

namespace Grimoire.Features.Logging.Retention;

/// <summary>
///     The retention worker. Every minute it deletes the saved messages older than <see cref="MessageRetention" />,
///     at most <see cref="MessageBatch" /> a tick. On its first tick and then once a day it trims each member's
///     profile history to the newest <see cref="HistoryKept" />.
/// </summary>
internal sealed class LogRetention(GrimoireEnv env) : EffectBackgroundService(env, TimeSpan.FromMinutes(1))
{
    /// <summary>The most saved messages one tick deletes.</summary>
    public const int MessageBatch = 5_000;

    /// <summary>Kept per member: avatars and display names per guild, usernames per user.</summary>
    public const int HistoryKept = 3;

    /// <summary>How long a saved message is kept.</summary>
    public static readonly TimeSpan MessageRetention = TimeSpan.FromDays(31);

    private readonly Atom<Option<DateTimeOffset>> _lastTrim = Atom(Option<DateTimeOffset>.None);

    protected override Eff<GrimoireRuntime, Unit> Tick() =>
        from now in Clock<GrimoireRuntime>.UtcNow
        from _ in Items.Item("saved messages",
            PurgeSavedMessages<GrimoireRuntime>.Run(now - MessageRetention, MessageBatch))
        from __ in Effect.When(HistoryTrimSchedule.IsDue(this._lastTrim.Value, now), TrimHistory(now))
        select unit;

    /// <summary>The trim as its own item; the time is kept only when it succeeds.</summary>
    private Eff<GrimoireRuntime, Unit> TrimHistory(DateTimeOffset now) =>
        Items.Item("user history",
            from _ in TrimUserHistory<GrimoireRuntime>.Run(HistoryKept)
            from __ in Trimmed(now)
            select unit);

    private Eff<GrimoireRuntime, Unit> Trimmed(DateTimeOffset at) =>
        Eff<GrimoireRuntime, Unit>.Lift(() =>
        {
            this._lastTrim.Swap(_ => Some(at));
            return unit;
        });
}

/// <summary>Whether the profile history trim is due.</summary>
public static class HistoryTrimSchedule
{
    /// <summary>How often the trim runs after the first.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromDays(1);

    /// <summary>Due when it hasn't run since startup, or last ran at least <see cref="Every" /> ago.</summary>
    [Pure]
    public static bool IsDue(Option<DateTimeOffset> lastTrim, DateTimeOffset now) =>
        lastTrim.Match(last => now - last >= Every, () => true);
}
