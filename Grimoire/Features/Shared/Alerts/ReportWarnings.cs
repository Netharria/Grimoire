// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Workers;
using LanguageExt;
using LanguageExt.Traits;
using Microsoft.Extensions.Logging;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Shared.Alerts;

/// <summary>
///     Writes the batched warnings every 30 seconds, and once a day, at the report time, posts the unreported ones to
///     the warning channel and prunes old rows, as two items of one worker, the write first. On shutdown the batch is
///     written once more.
/// </summary>
public sealed partial class WarningReports(
    GrimoireEnv env,
    AlertSettings settings,
    ILogger<WarningReports> logger
) : EffectBackgroundService(env, Interval)
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    private readonly Atom<Option<DateOnly>> _done = Atom(Option<DateOnly>.None);

    protected override Eff<GrimoireRuntime, Unit> Tick() =>
        from _ in this.Items.Item("flush", FlushWarnings<GrimoireRuntime>.Run)
        from __ in this.Items.Item(
            "report",
            ReportWarnings<GrimoireRuntime>.Run(settings, this._done).Map(_ => unit)
        )
        select unit;

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        var flushed = await this.RunAsync(FlushWarnings<GrimoireRuntime>.Run, cancellationToken);
        if (flushed is Fin<Unit>.Fail(var error))
        {
            var lost = await this.RunAsync(Warnings<GrimoireRuntime>.Drain, CancellationToken.None);
            LogShutdownFlushFailed(
                logger,
                Boundary<GrimoireRuntime>.ExceptionOf(error).OrNull(),
                lost.Match(warnings => warnings.Count, _ => 0),
                error.Message
            );
        }
    }

    [LoggerMessage(
        LogLevel.Error,
        "Could not write the batched warnings at shutdown; {Kinds} kinds of warning lost: {Reason}"
    )]
    private static partial void LogShutdownFlushFailed(
        ILogger logger,
        Exception? exception,
        int kinds,
        string reason
    );
}

/// <summary>
///     Writes the batched warnings, one statement per kind in one transaction. A failed write puts the batch back for
///     the next try and fails the item.
/// </summary>
public static class FlushWarnings<RT>
    where RT : Has<Eff<RT>, IWarningsIO>,
        Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ILogIO>
{
    public static Eff<RT, Unit> Run =>
        from batch in Warnings<RT>.Drain
        from _ in Effect.Unless(batch.IsEmpty, Write(batch))
        select unit;

    private static Eff<RT, Unit> Write(Seq<PendingWarning> batch) =>
        from result in Boundary<RT>.Attempt(Db<RT>.Transaction(session => AddAll(session, batch)))
        from _ in result.Match(
            _ => Telemetry<RT>.Tag(AlertTelemetry.Flushed(batch.Count)),
            error => Warnings<RT>.Restore(batch).Bind(_ => Eff<RT, Unit>.Fail(error))
        )
        select unit;

    private static IO<Unit> AddAll(IDatabaseSession session, Seq<PendingWarning> batch) =>
        batch.Fold(IO.pure(unit), (written, warning) =>
            written.Bind(_ => session.Execute(AlertSql.Add(warning)).Map(_ => unit))
        );
}

/// <summary>
///     The daily report: once the report time has passed and today's report isn't done, prunes old warnings and guild
///     issues, then posts the unreported warnings and marks them reported. A restart knows the day is done from the
///     rows reported since today's report time.
/// </summary>
public static class ReportWarnings<RT>
    where RT : Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, IDiscordIO>
{
    public static Eff<RT, ReportOutcome> Run(AlertSettings settings, Atom<Option<DateOnly>> done) =>
        from now in Clock<RT>.UtcNow
        from outcome in IfDue(settings, done, now)
        from _ in Telemetry<RT>.Tag(AlertTelemetry.Report(outcome))
        select outcome;

    private static Eff<RT, ReportOutcome> IfDue(
        AlertSettings settings,
        Atom<Option<DateOnly>> done,
        DateTimeOffset now
    ) =>
        ReportSchedule.Due(done.Value, now, settings.ReportTime)
            ? Report(settings, done, now)
            : Eff<RT, ReportOutcome>.Pure(ReportOutcome.NotDue);

    private static Eff<RT, ReportOutcome> Report(
        AlertSettings settings,
        Atom<Option<DateOnly>> done,
        DateTimeOffset now
    ) =>
        from _ in Db<RT>.Execute(AlertSql.Prune(now - AlertSql.Kept))
        from __ in Db<RT>.Execute(GuildIssueSql.Prune(now - GuildIssueSql.Kept))
        from reported in Db<RT>.QuerySingle<bool>(
            AlertSql.ReportedSince(
                ReportSchedule.ReportTimeOn(ReportSchedule.Today(now), settings.ReportTime)
            )
        )
        from outcome in UnlessReported(reported, settings, now)
        from ___ in MarkDone(done, ReportSchedule.Today(now))
        select outcome;

    private static Eff<RT, ReportOutcome> UnlessReported(
        bool reported,
        AlertSettings settings,
        DateTimeOffset now
    ) =>
        reported
            ? Eff<RT, ReportOutcome>.Pure(ReportOutcome.DoneBeforeRestart)
            : ToChannel(settings, now);

    private static Eff<RT, ReportOutcome> ToChannel(AlertSettings settings, DateTimeOffset now) =>
        settings.WarningChannel.Match(
            channel => Post(channel, now),
            () => Eff<RT, ReportOutcome>.Pure(ReportOutcome.NoChannel)
        );

    private static Eff<RT, ReportOutcome> Post(ChannelId channel, DateTimeOffset now) =>
        from rows in Db<RT>.Query<AlertSql.Row>(AlertSql.Open())
        from outcome in Posted(channel, rows.Map(row => row.ToOccurrence()), now)
        select outcome;

    private static Eff<RT, ReportOutcome> Posted(
        ChannelId channel,
        Seq<WarningOccurrence> open,
        DateTimeOffset now
    ) =>
        open.IsEmpty
            ? Eff<RT, ReportOutcome>.Pure(ReportOutcome.Empty)
            : from _ in Send(channel, AlertMessages.Report(open, ReportSchedule.Today(now)))
            from __ in Db<RT>.Execute(
                AlertSql.MarkReported(open.Map(occurrence => occurrence.Id), now)
            )
            select ReportOutcome.Posted;

    /// <summary>The post, never retried. A missing channel is logged here; every failure fails the item.</summary>
    private static Eff<RT, Unit> Send(ChannelId channel, DiscordMessageBuilder report) =>
        from result in Boundary<RT>.Attempt(Discord<RT>.SendMessage(channel, report))
        from _ in result.Match(
            _ => Effect.Done<RT>(),
            error => Missing(channel, error).Bind(_ => Eff<RT, Unit>.Fail(error))
        )
        select unit;

    private static Eff<RT, Unit> Missing(ChannelId channel, Error error) =>
        Effect.When(
            error is NotFound,
            Log<RT>.Warning(
                Category,
                None,
                "Warning channel {Channel} not found; the report waits",
                channel
            )
        );

    private const string Category = "Grimoire.Features.Shared.Alerts.ReportWarnings";

    private static Eff<RT, Unit> MarkDone(Atom<Option<DateOnly>> done, DateOnly today) =>
        Eff<RT, Unit>.Lift(() =>
        {
            done.Swap(_ => today);
            return unit;
        });
}

/// <summary>When the daily report is due. Pure.</summary>
public static class ReportSchedule
{
    /// <summary>Past today's report time, and today's report isn't done.</summary>
    [Pure]
    public static bool Due(Option<DateOnly> done, DateTimeOffset now, TimeOnly reportTime) =>
        now >= ReportTimeOn(Today(now), reportTime) && done != Some(Today(now));

    /// <summary>Today's report time, in UTC.</summary>
    [Pure]
    public static DateTimeOffset ReportTimeOn(DateOnly day, TimeOnly time) =>
        new(day.ToDateTime(time), TimeSpan.Zero);

    [Pure]
    public static DateOnly Today(DateTimeOffset now) => DateOnly.FromDateTime(now.UtcDateTime);
}
