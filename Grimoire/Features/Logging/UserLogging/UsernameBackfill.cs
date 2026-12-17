// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Functional.Workers;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Logging.UserLogging;

/// <summary>
///     Records a username for each user ranked on a leaderboard who has none, asking Discord once per user. Once per
///     start, a page of users each tick until a page comes back short; a failed page is tried again on the next tick.
/// </summary>
internal sealed class UsernameBackfill(GrimoireEnv env) : EffectBackgroundService(env, TimeSpan.FromMinutes(1))
{
    private readonly Atom<Option<UserId>> _cursor = Atom(Some(new UserId(0)));

    /// <summary>One page per tick, from where the last tick stopped; nothing once a page comes back short.</summary>
    protected override Eff<GrimoireRuntime, Unit> Tick() =>
        this._cursor.Value.Match(
            after => Items.Item("usernames",
                from next in BackfillUsernames<GrimoireRuntime>.Page(after)
                from _ in Moved(next)
                select unit),
            () => Effect.Done<GrimoireRuntime>());

    private Eff<GrimoireRuntime, Unit> Moved(Option<UserId> next) =>
        Eff<GrimoireRuntime, Unit>.Lift(() =>
        {
            this._cursor.Swap(_ => next);
            return unit;
        });
}

/// <summary>What came of asking for one user: the <c>grimoire.user.backfill.outcome</c> tag.</summary>
public enum BackfillOutcome
{
    /// <summary>Their username was recorded.</summary>
    Recorded,

    /// <summary>The account was deleted; its placeholder username was recorded.</summary>
    Deleted,

    /// <summary>A username was recorded for them meanwhile, by a join, an update or the startup sync.</summary>
    Unchanged,

    /// <summary>Discord doesn't know the id; asked again on the next start.</summary>
    Unknown
}

/// <summary>
///     The backfill, one page at a time: unnamed users in id order after a cursor, each asked for in turn. A user
///     Discord doesn't know is skipped; any other failure fails the page, which the next tick starts again.
/// </summary>
public static class BackfillUsernames<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public const int Batch = 50;

    /// <summary>The page of users after <paramref name="after" />; the cursor for the next page, or None after the last.</summary>
    public static Eff<RT, Option<UserId>> Page(UserId after) =>
        from users in Db<RT>.Query<UserId>(UserLogSql.Unnamed(after, Batch))
        from _ in users.Traverse(Ask).As()
        select BackfillUsernames.Next(users, Batch);

    private static Eff<RT, BackfillOutcome> Ask(UserId user) =>
        from found in Effect.OrNone(Discord<RT>.GetUser(user))
        from outcome in Recorded(found)
        from _ in Telemetry<RT>.Count(Counter.UsernameBackfill,
            Tags.Of((TelemetryNames.BackfillOutcome, BackfillUsernames.Tag(outcome))))
        select outcome;

    private static Eff<RT, BackfillOutcome> Recorded(Option<UserSnapshot> found) =>
        found.Match(Record, () => Eff<RT, BackfillOutcome>.Pure(BackfillOutcome.Unknown));

    private static Eff<RT, BackfillOutcome> Record(UserSnapshot user) =>
        from at in Clock<RT>.UtcNow
        from rows in Db<RT>.Transaction(session =>
            from _ in session.Execute(UserLogSql.Lock(user.Id))
            from rows in session.Execute(UserLogSql.RecordUsername(user.Id, user.Username, at))
            select rows)
        select BackfillUsernames.Outcome(user.Username, rows);
}

/// <summary>The backfill's decisions. Pure.</summary>
public static class BackfillUsernames
{
    [Pure]
    public static BackfillOutcome Outcome(Username username, int rows) =>
        rows == 0 ? BackfillOutcome.Unchanged
        : username.IsDeletedAccount ? BackfillOutcome.Deleted
        : BackfillOutcome.Recorded;

    /// <summary>The last user of a full page, where the next page starts; None after a short page.</summary>
    [Pure]
    public static Option<UserId> Next(Seq<UserId> page, int batch) =>
        page.Count < batch ? None : page.Last;

    [Pure]
    public static string Tag(BackfillOutcome outcome) => outcome switch
    {
        BackfillOutcome.Recorded => "recorded",
        BackfillOutcome.Deleted => "deleted",
        BackfillOutcome.Unchanged => "unchanged",
        BackfillOutcome.Unknown => "unknown",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null)
    };
}
