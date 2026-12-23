// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.RegularExpressions;
using Grimoire.Features.Shared.Alerts;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Telemetry;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Functional.Boundary;

/// <summary>
///     The interaction boundary: the module gate, then the route's permission, then the moderator call, then the act,
///     then the answer and its log. Every failure ends here as an ephemeral refusal, a log line and, for outages and
///     defects, an alert. Nothing defers: every answer is the interaction's first response. The effect never fails
///     with a Grimoire case.
/// </summary>
public static class InteractionBoundary<RT>
    where RT : Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, IAlertIO>,
        Has<Eff<RT>, IGuildLogIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, IGuildIssueIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, IDiscordIO>
{
    /// <summary>The whole run, inside the route's root span.</summary>
    public static Eff<RT, CommandOutcome> Run(
        Interaction interaction,
        IInteractionIO io,
        InteractionRoute<RT> route
    ) =>
        Clock<RT>.UtcNow.Bind(now =>
            Telemetry<RT>.Root(
                Operation.Interaction(
                    route.Name,
                    interaction.Invocation.Guild,
                    now - interaction.Invocation.CreatedAt
                ),
                Untraced(interaction, io, route)
                    .Bind(outcome => Finished(interaction, route, outcome).Map(_ => outcome))
            )
        );

    private static Eff<RT, CommandOutcome> Untraced(
        Interaction interaction,
        IInteractionIO io,
        InteractionRoute<RT> route
    ) =>
        interaction.Invocation.Guild.Match(
            None: () =>
                Failed(
                    interaction,
                    io,
                    route,
                    Error.New(
                        new InvariantViolationException(
                            $"Interaction {route.Name} came from outside a guild."
                        )
                    )
                ),
            Some: guild =>
                Boundary<RT>
                    .Attempt(Settings<RT>.IsEnabled(guild, route.Gate))
                    .Bind(gate =>
                        gate.Match(
                            Fail: error => Failed(interaction, io, route, error),
                            Succ: enabled =>
                                !enabled
                                    ? Failed(interaction, io, route, CommandBoundary.ModuleDisabled)
                                : !Holds(interaction.Invocation.Permissions, route.Requires)
                                    ? Failed(
                                        interaction,
                                        io,
                                        route,
                                        MissingPermission(route.Requires)
                                    )
                                : Read(interaction, io, route)
                        )
                    )
        );

    private static Eff<RT, CommandOutcome> Failed(
        Interaction interaction,
        IInteractionIO io,
        InteractionRoute<RT> route,
        Error error
    ) =>
        from shuttingDown in Boundary<RT>.ShuttingDown
        let outcome = Outcome.Classify(error, shuttingDown)
        from _ in Respond(interaction, io, route, outcome, error)
        from __ in BotRefusals<RT>.Report(error, Category)
        select outcome;

    private static Eff<RT, Unit> Respond(
        Interaction interaction,
        IInteractionIO io,
        InteractionRoute<RT> route,
        CommandOutcome outcome,
        Error error
    ) =>
        outcome switch
        {
            _ when Outcome.IsRefusal(outcome) => from _ in Log<RT>.Information(
                Category,
                "Interaction {Route} rejected in guild {GuildId}: {Reason}",
                route.Name,
                GuildOf(interaction),
                error.Messages
            )
            from __ in Refuse(io, route, Replies.Refusal(error))
            select unit,
            CommandOutcome.Cancelled => Log<RT>.Information(
                Category,
                "Interaction {Route} was cancelled by shutdown",
                route.Name
            ),
            _ => Crashed(interaction, io, route, outcome, error),
        };

    private const string Category = "Grimoire.Interactions";

    private static ulong? GuildOf(Interaction interaction) =>
        interaction.Invocation.Guild.Map(id => id.Value).ToNullable();

    /// <summary>Sends a refusal or the generic reply. Its failure is only logged: the alert, if any, already went.</summary>
    private static Eff<RT, Unit> Refuse(
        IInteractionIO io,
        InteractionRoute<RT> route,
        DiscordEmbed embed
    ) =>
        Boundary<RT>.Quietly(
            Eff<RT, Unit>.LiftIO(io.Refuse(embed)),
            Category,
            "Could not send the error reply for interaction {Route}",
            route.Name
        );

    /// <summary>An outage or a defect: logged and alerted first, then the reply is sent.</summary>
    private static Eff<RT, Unit> Crashed(
        Interaction interaction,
        IInteractionIO io,
        InteractionRoute<RT> route,
        CommandOutcome outcome,
        Error error
    ) =>
        from errorId in Telemetry<RT>.ErrorId
        from _ in Log<RT>.Error(
            Category,
            Boundary<RT>.ExceptionOf(error),
            "Error on Interaction: [ID {ErrorId}] {Route} ({Outcome}) in guild {GuildId}: {Reason}",
            errorId,
            route.Name,
            outcome,
            GuildOf(interaction),
            error.Message
        )
        from __ in Alerts<RT>.Send(
            new Alert
            {
                Severity = AlertSeverity.Urgent,
                Type =
                    outcome is CommandOutcome.Unavailable
                        ? AlertType.Unavailable
                        : AlertType.UnhandledException,
                Discriminator = $"interaction {route.Name}",
                Message =
                    outcome is CommandOutcome.Unavailable
                        ? $"Interaction {route.Name} could not reach a dependency [Id `{errorId}`]: {error.Message}"
                        : $"Encountered exception while answering interaction {route.Name} [Id `{errorId}`]",
                Exception = Boundary<RT>.ExceptionOf(error),
                Guild = interaction.Invocation.Guild,
                TraceId = errorId,
            }
        )
        from ___ in Refuse(io, route, Replies.GenericInteraction(errorId))
        select unit;

    /// <summary>Administrator holds every permission.</summary>
    private static bool Holds(DiscordPermissions permissions, DiscordPermission permission) =>
        permissions.HasPermission(permission)
        || permissions.HasPermission(DiscordPermission.Administrator);

    /// <summary>What a route refuses an invoker without its permission with.</summary>
    public static Forbidden MissingPermission(DiscordPermission permission) =>
        new($"You need the {PermissionName(permission)} permission to do this.");

    private static Eff<RT, CommandOutcome> Read(
        Interaction interaction,
        IInteractionIO io,
        InteractionRoute<RT> route
    ) =>
        Boundary<RT>
            .Attempt(
                from input in ModeratorCallRead<RT>.Of(interaction.Invocation, interaction.Member)
                from call in Effect.Validated<RT, ModeratorCall>(
                    ModeratorCall.Of(interaction.Invocation, input)
                )
                select call
            )
            .Bind(read =>
                read.Match(
                    Fail: error => Failed(interaction, io, route, error),
                    Succ: call => Act(interaction, io, route, call)
                )
            );

    private static Eff<RT, CommandOutcome> Act(
        Interaction interaction,
        IInteractionIO io,
        InteractionRoute<RT> route,
        ModeratorCall call
    ) =>
        Boundary<RT>
            .Attempt(Eff<RT, Unit>.Pure(unit).Bind(_ => route.Act(interaction, call)))
            .Bind(acted =>
                acted.Match(
                    Fail: error => Failed(interaction, io, route, error),
                    Succ: answer => Send(interaction, io, route, answer)
                )
            );

    /// <summary>Sends the answer, then posts its log. A failed answer is reported, never retried.</summary>
    private static Eff<RT, CommandOutcome> Send(
        Interaction interaction,
        IInteractionIO io,
        InteractionRoute<RT> route,
        Answer answer
    ) =>
        Boundary<RT>
            .Attempt(Eff<RT, Unit>.LiftIO(io.Answer(answer)))
            .Bind(sent =>
                sent.Match(
                    Fail: error =>
                        ReportAnswerFailure(interaction, route, "answer", error)
                            .Map(_ => CommandOutcome.Success),
                    Succ: _ =>
                        answer.Log.Match(
                            log =>
                                Boundary<RT>
                                    .Attempt(GuildLogs<RT>.Post(log))
                                    .Bind(posted =>
                                        posted.Match(
                                            Fail: error =>
                                                ReportAnswerFailure(
                                                        interaction,
                                                        route,
                                                        "guild log post",
                                                        error
                                                    )
                                                    .Map(_ => CommandOutcome.Success),
                                            Succ: _ =>
                                                Eff<RT, CommandOutcome>.Pure(CommandOutcome.Success)
                                        )
                                    ),
                            () => Eff<RT, CommandOutcome>.Pure(CommandOutcome.Success)
                        )
                )
            );

    private static Eff<RT, Unit> ReportAnswerFailure(
        Interaction interaction,
        InteractionRoute<RT> route,
        string step,
        Error error
    ) =>
        from _ in Log<RT>.Warning(
            Category,
            Boundary<RT>.ExceptionOf(error),
            "Interaction {Route}: the {Step} failed: {Reason}",
            route.Name,
            step,
            error.Message
        )
        from __ in Alerts<RT>.Send(
            new Alert
            {
                Severity = AlertSeverity.Warning,
                Type = AlertType.InteractionAnswerFailure,
                Discriminator = $"interaction {route.Name}",
                Message = $"Interaction {route.Name}: the {step} failed: {error.Message}",
                Exception = Boundary<RT>.ExceptionOf(error),
                Guild = interaction.Invocation.Guild,
            }
        )
        from ___ in BotRefusals<RT>.Report(error, Category)
        select unit;

    /// <summary>A permission's name as Discord's settings show it: "Manage Server", "Manage Channels".</summary>
    [Pure]
    public static string PermissionName(DiscordPermission permission) =>
        permission switch
        {
            DiscordPermission.ManageGuild => "Manage Server",
            _ => Regex.Replace(permission.ToString(), "(?<=[a-z])(?=[A-Z])", " "),
        };

    /// <summary>
    ///     The "finished" line, inside the root span. Timed from Discord's timestamp. A failure
    ///     here is only that line lost.
    /// </summary>
    private static Eff<RT, Unit> Finished(
        Interaction interaction,
        InteractionRoute<RT> route,
        CommandOutcome outcome
    ) =>
        Boundary<RT>
            .Attempt(
                from now in Clock<RT>.UtcNow
                let elapsedMs = (long)(now - interaction.Invocation.CreatedAt).TotalMilliseconds
                from _ in Log<RT>.Information(
                    Category,
                    "Interaction {Route} finished with {Outcome} in {DurationMs}ms (Guild {GuildId})",
                    route.Name,
                    outcome,
                    elapsedMs,
                    GuildOf(interaction)
                )
                select unit
            )
            .Map(_ => unit);
}
