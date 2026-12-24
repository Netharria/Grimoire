// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Workers;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Logging.Retention;

/// <summary>
///     The retention worker. Every minute it deletes the saved messages older than <see cref="MessageRetention" />,
///     at most <see cref="MessageBatch" /> a tick. On its first tick and then once a day it trims each member's
///     profile history to the newest <see cref="HistoryKept" />.
/// </summary>
internal sealed class LogRetention(GrimoireEnv env)
    : EffectBackgroundService(env, TimeSpan.FromMinutes(1))
{
    protected override Eff<GrimoireRuntime, Unit> Tick() =>
        from now in Clock<GrimoireRuntime>.UtcNow
        from _ in this.Items.Item(
            "saved messages",
            PurgeSavedMessages<GrimoireRuntime>.Run(now - MessageRetention, MessageBatch)
        )
        from __ in Effect.When(
            IntervalSchedule.IsDue(this._lastTrim.Value, now, TrimEvery),
            this.TrimHistory(now)
        )
        select unit;

    /// <summary>The most saved messages one tick deletes.</summary>
    public const int MessageBatch = 5_000;

    /// <summary>How long a saved message is kept.</summary>
    public static readonly TimeSpan MessageRetention = TimeSpan.FromDays(31);

    /// <summary>How often the trim runs after the first.</summary>
    public static readonly TimeSpan TrimEvery = TimeSpan.FromDays(1);

    private readonly Atom<Option<DateTimeOffset>> _lastTrim = Atom(Option<DateTimeOffset>.None);

    /// <summary>The trim as its own item; the time is kept only when it succeeds.</summary>
    private Eff<GrimoireRuntime, Unit> TrimHistory(DateTimeOffset now) =>
        this.Items.Item(
            "user history",
            from _ in TrimUserHistory<GrimoireRuntime>.Run(HistoryKept)
            from __ in this.Trimmed(now)
            select unit
        );

    /// <summary>Kept per member: avatars and display names per guild, usernames per user.</summary>
    public const int HistoryKept = 3;

    private Eff<GrimoireRuntime, Unit> Trimmed(DateTimeOffset at) =>
        Eff<GrimoireRuntime, Unit>.Lift(() =>
        {
            this._lastTrim.Swap(_ => Some(at));
            return unit;
        });
}

/// <summary>
///     Deletes the oldest saved messages created at or before the cutoff, at most a batch, with their history,
///     attachments, reactions and proxy links.
/// </summary>
public static class PurgeSavedMessages<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>
{
    public static Eff<RT, Unit> Run(DateTimeOffset cutoff, int batch) =>
        from deleted in Db<RT>.Execute(RetentionSql.PurgeMessages(cutoff, batch))
        from _ in RetentionTelemetry<RT>.Deleted(RetainedTable.Messages, deleted)
        select unit;
}

/// <summary>
///     Trims every member's avatars and display names (per guild) and every user's usernames to the newest
///     <c>keep</c>, in one statement.
/// </summary>
public static class TrimUserHistory<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>
{
    public static Eff<RT, Unit> Run(int keep) =>
        from trimmed in Db<RT>.WriteReturning<RetentionSql.TrimmedCounts>(
            RetentionSql.TrimHistory(keep)
        )
        from _ in RetentionTelemetry<RT>.Deleted(RetainedTable.Avatars, trimmed.Avatars)
        from __ in RetentionTelemetry<RT>.Deleted(RetainedTable.DisplayNames, trimmed.DisplayNames)
        from ___ in RetentionTelemetry<RT>.Deleted(RetainedTable.Usernames, trimmed.Usernames)
        select unit;
}
