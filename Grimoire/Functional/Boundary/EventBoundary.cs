// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Alerts;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using LanguageExt;
using LanguageExt.Traits;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Unit = LanguageExt.Unit;

namespace Grimoire.Functional.Boundary;

/// <summary>
///     The event boundary: runs a handler's effect and reports a failure by its case. The
///     effect never fails with a Grimoire case, so nothing reaches DSharpPlus's <c>IClientErrorHandler</c>.
/// </summary>
public static class EventBoundary<RT>
    where RT : Has<Eff<RT>, ILogIO>, Has<Eff<RT>, IAlertIO>, Has<Eff<RT>, IGuildIssueIO>, Has<Eff<RT>, ITelemetryIO>
{
    private const string Category = "Grimoire.Events";

    /// <summary>The handler's effect inside its root span; a failure is reported inside it too.</summary>
    public static Eff<RT, CommandOutcome> Run(string handler, Option<GuildId> guild, Eff<RT, Unit> effect) =>
        Telemetry<RT>.Root(Operation.Event(handler, guild),
            Boundary<RT>.Attempt(effect).Bind(result => result.Match(
                Succ: _ => Eff<RT, CommandOutcome>.Pure(CommandOutcome.Success),
                Fail: error => Failed(handler, guild, error))));

    /// <summary>
    ///     A handler made of steps, inside its root span. Each failed step is reported under
    ///     <c>handler.step</c>, and the span's outcome is the worst of them; a failure of the whole effect is reported as
    ///     <see cref="Run" /> reports it.
    /// </summary>
    public static Eff<RT, CommandOutcome> RunSteps(string handler, Option<GuildId> guild,
        Eff<RT, Seq<StepFailure>> steps) =>
        Telemetry<RT>.Root(Operation.Event(handler, guild),
            Boundary<RT>.Attempt(steps).Bind(result => result.Match(
                Succ: failures => StepsFailed(handler, guild, failures),
                Fail: error => Failed(handler, guild, error))));

    private static Eff<RT, CommandOutcome> StepsFailed(string handler, Option<GuildId> guild,
        Seq<StepFailure> failures) =>
        failures.IsEmpty
            ? Eff<RT, CommandOutcome>.Pure(CommandOutcome.Success)
            : from shuttingDown in Boundary<RT>.ShuttingDown
              from _ in ReportSteps(handler, guild, failures, shuttingDown)
              select Outcome.Classify(Error.Many(failures.Map(failure => failure.Error)), shuttingDown);

    private static Eff<RT, Unit> ReportSteps(string handler, Option<GuildId> guild, Seq<StepFailure> failures,
        bool shuttingDown) =>
        failures.Fold(Eff<RT, Unit>.Pure(unit),
            (reported, failure) => reported.Bind(_ => StepFailed(handler, guild, failure, shuttingDown)));

    private static Eff<RT, Unit> StepFailed(string handler, Option<GuildId> guild, StepFailure failure,
        bool shuttingDown) =>
        from outcome in Eff<RT, CommandOutcome>.Pure(Outcome.Classify(failure.Error, shuttingDown))
        from _ in Telemetry<RT>.Event(TelemetryNames.StepFailedEvent, Tags.Of(
            (TelemetryNames.Step, failure.Step),
            (TelemetryNames.Outcome, outcome.ToString())))
        from __ in Telemetry<RT>.Count(Counter.StepFailures, Tags.Of(
            (TelemetryNames.Handler, handler),
            (TelemetryNames.Step, failure.Step),
            (TelemetryNames.Outcome, outcome.ToString())))
        from ___ in LogOrReport($"{handler}.{failure.Step}", guild, failure.Error, outcome)
        from ____ in BotRefusals<RT>.Report(failure.Error, Category)
        select unit;

    private static Eff<RT, CommandOutcome> Failed(string handler, Option<GuildId> guild, Error error) =>
        from shuttingDown in Boundary<RT>.ShuttingDown
        let outcome = Outcome.Classify(error, shuttingDown)
        from _ in LogOrReport(handler, guild, error, outcome)
        from __ in BotRefusals<RT>.Report(error, Category)
        select outcome;

    /// <summary>A missing thing or a shutdown is only logged; anything else is reported, by how bad it is.</summary>
    private static Eff<RT, Unit> LogOrReport(string handler, Option<GuildId> guild, Error error,
        CommandOutcome outcome) =>
        outcome switch
        {
            CommandOutcome.NotFound => Log<RT>.Debug(Category,
                "Event handler {HandlerName} found nothing to act on in guild {GuildId}: {Reason}",
                handler, GuildOf(guild), error.Messages),
            CommandOutcome.Cancelled => Log<RT>.Information(Category,
                "Event handler {HandlerName} was cancelled by shutdown", handler),
            CommandOutcome.Invalid or CommandOutcome.Forbidden => Report(handler, guild, error, outcome,
                LogLevel.Warning, AlertSeverity.Warning),
            _ => Report(handler, guild, error, outcome, LogLevel.Error, AlertSeverity.Urgent)
        };

    private static Eff<RT, Unit> Report(string handler, Option<GuildId> guild, Error error, CommandOutcome outcome,
        LogLevel level, AlertSeverity severity) =>
        from errorId in Telemetry<RT>.ErrorId
        from _ in Log<RT>.Write(new LogEntry(level, Category,
            "Event handler {HandlerName} failed ({Outcome}) in guild {GuildId}: {Reason}",
            [handler, outcome, GuildOf(guild), error.Messages], Boundary<RT>.ExceptionOf(error)))
        from __ in Alerts<RT>.Send(new Alert
        {
            Severity = severity,
            Type = outcome switch
            {
                CommandOutcome.Defect => "UnhandledException",
                CommandOutcome.Unavailable => "Unavailable",
                _ => "EventHandlerFailure"
            },
            Discriminator = handler,
            Message = $"{handler} failed ({outcome}) [Id `{errorId}`]: {error.Messages}",
            Exception = Boundary<RT>.ExceptionOf(error).OrNull(),
            GuildId = guild.ToNullable(),
            TraceId = errorId
        })
        select unit;

    private static ulong? GuildOf(Option<GuildId> guild) => guild.Map(id => id.Value).ToNullable();
}

/// <summary>
///     Where a handler's effect meets DSharpPlus. The handler builds its effect from a Grimoire record copied out of the
///     event args and hands it here; a throw while building it is caught and reported as a defect.
/// </summary>
/// <summary>A step of a handler that failed: its name, bounded, and its error.</summary>
public sealed record StepFailure(string Step, Error Error);

public sealed partial class EventRunner(GrimoireEnv env, IHostApplicationLifetime lifetime, ILogger<EventRunner> logger)
{
    public Task Run(string handler, Option<GuildId> guild, Func<Eff<GrimoireRuntime, Unit>> effect) =>
        this.Execute(handler, EventBoundary<GrimoireRuntime>.Run(handler, guild,
            Eff<GrimoireRuntime, Unit>.Pure(unit).Bind(_ => effect())));

    /// <summary>A handler made of steps, each reported by its name (<see cref="EventBoundary{RT}.RunSteps" />).</summary>
    public Task RunSteps(string handler, Option<GuildId> guild, Func<Eff<GrimoireRuntime, Seq<StepFailure>>> steps) =>
        this.Execute(handler, EventBoundary<GrimoireRuntime>.RunSteps(handler, guild,
            Eff<GrimoireRuntime, Unit>.Pure(unit).Bind(_ => steps())));

    private async Task Execute(string handler, Eff<GrimoireRuntime, CommandOutcome> boundary)
    {
        using var linkedEnvIO = LinkedEnvIO.To(lifetime.ApplicationStopping);
        var envIO = linkedEnvIO.Env;
        var result = await boundary.RunAsync(new GrimoireRuntime(env), envIO);
        if (result is Fin<CommandOutcome>.Fail(var error))
            LogBoundaryFailed(logger, Boundary<GrimoireRuntime>.ExceptionOf(error).OrNull(), handler, error.Message);
    }

    [LoggerMessage(LogLevel.Error, "The event boundary for {HandlerName} failed without reporting: {Reason}")]
    private static partial void LogBoundaryFailed(ILogger logger, Exception? exception, string handlerName,
        string reason);
}
