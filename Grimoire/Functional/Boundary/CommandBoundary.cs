// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Lock;
using Grimoire.Features.Shared.Alerts;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Functional.Boundary;

/// <summary>
///     The command boundary: privacy, then the module gate, then the command's reads, then validate, then defer,
///     then act, then render. Every
///     failure ends here as a reply, a log line and, for outages and defects, an alert; a failure to read the privacy
///     is answered as for a public command. A throw while building the input or the act is a defect. The effect never
///     fails with a Grimoire case; only a cancelled run can make it fail, which the runner handles.
/// </summary>
public static class CommandBoundary<RT>
    where RT : Has<Eff<RT>, ICommandIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, IAlertIO>,
        Has<Eff<RT>, IGuildLogIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, IGuildIssueIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, IThreadLockIO>,
        Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, IDiscordIO>
{
    /// <summary>
    ///     The whole run inside the command's root span, so every call it makes nests under it and the
    ///     generic reply's id is its trace id. <paramref name="gate" /> is the command's <c>[ModuleGate]</c>.
    /// </summary>
    public static Eff<RT, CommandOutcome> Run<TIn>(
        Invocation invocation,
        Eff<RT, Privacy> privacy,
        Func<Invocation, Validation<Error, TIn>> input,
        Func<TIn, Eff<RT, Reply>> act,
        Option<Module> gate = default
    ) =>
        Run(
            invocation,
            privacy,
            _ => Eff<RT, Unit>.Pure(unit),
            (valid, _) => input(valid),
            act,
            gate
        );

    /// <summary>What a ported command whose module is off is refused with. No guild issue.</summary>
    public static readonly Forbidden ModuleDisabled = CommandBoundary.ModuleDisabled;

    /// <summary>
    ///     A command that reads before it validates: <paramref name="read" /> runs after the module gate, inside the
    ///     root span, and its value goes to <paramref name="input" />. A failed read is answered as any failure.
    /// </summary>
    public static Eff<RT, CommandOutcome> Run<TRead, TIn>(
        Invocation invocation,
        Eff<RT, Privacy> privacy,
        Func<Invocation, Eff<RT, TRead>> read,
        Func<Invocation, TRead, Validation<Error, TIn>> input,
        Func<TIn, Eff<RT, Reply>> act,
        Option<Module> gate = default
    ) =>
        Traced(invocation, privacy, gate, read, input, (valid, delivery, value) =>
            DeferAndAct(valid, delivery, value, act)
        );

    private static Eff<RT, CommandOutcome> Traced<TRead, TIn>(
        Invocation invocation,
        Eff<RT, Privacy> privacy,
        Option<Module> gate,
        Func<Invocation, Eff<RT, TRead>> read,
        Func<Invocation, TRead, Validation<Error, TIn>> input,
        Func<Invocation, Delivery, TIn, Eff<RT, CommandOutcome>> finish
    ) =>
        Clock<RT>.UtcNow.Bind(now =>
            Telemetry<RT>.Root(
                Operation.Command(invocation, now - invocation.CreatedAt),
                Untraced(invocation, privacy, gate, read, input, finish)
                    .Bind(outcome => Finished(invocation, outcome).Map(_ => outcome))
            )
        );

    private static Eff<RT, CommandOutcome> Untraced<TRead, TIn>(
        Invocation invocation,
        Eff<RT, Privacy> privacy,
        Option<Module> gate,
        Func<Invocation, Eff<RT, TRead>> read,
        Func<Invocation, TRead, Validation<Error, TIn>> input,
        Func<Invocation, Delivery, TIn, Eff<RT, CommandOutcome>> finish
    ) =>
        Boundary<RT>
            .Attempt(privacy)
            .Bind(privacyRead =>
                privacyRead.Match(
                    Fail: error => Failed(invocation, Delivery.Public, error),
                    Succ: chosen =>
                        ThreadLockGate<RT>
                            .Applies(invocation)
                            .Bind(applies =>
                                Locked(
                                    invocation,
                                    ThreadLockGate.Decide(applies, invocation.Kind, chosen),
                                    gate,
                                    read,
                                    input,
                                    finish
                                )
                            )
                )
            );

    private static Eff<RT, CommandOutcome> Locked<TRead, TIn>(
        Invocation invocation,
        LockedCall call,
        Option<Module> gate,
        Func<Invocation, Eff<RT, TRead>> read,
        Func<Invocation, TRead, Validation<Error, TIn>> input,
        Func<Invocation, Delivery, TIn, Eff<RT, CommandOutcome>> finish
    ) =>
        call switch
        {
            LockedCall.Silent => SilentInLockedThread(invocation),
            LockedCall.Run(var privacy) => DeliveryRules
                .For(privacy, invocation.Kind)
                .Match(
                    None: () => PrivateOnText(invocation),
                    Some: delivery => Gate(invocation, delivery, gate, read, input, finish)
                ),
        };

    private static Eff<RT, CommandOutcome> SilentInLockedThread(Invocation invocation) =>
        from _ in Log<RT>.Debug(
            Category,
            "Command {Command} came from a member a thread lock applies to; not answered in guild {GuildId}",
            invocation.Command,
            GuildOf(invocation)
        )
        select CommandOutcome.ThreadLocked;

    private static Eff<RT, CommandOutcome> Failed(
        Invocation invocation,
        Delivery delivery,
        Error error
    ) =>
        from shuttingDown in Boundary<RT>.ShuttingDown
        let outcome = Outcome.Classify(error, shuttingDown)
        let refuseVia = RefusalDelivery(invocation.Kind, delivery)
        from result in Respond(invocation, refuseVia, outcome, error)
        from __ in BotRefusals<RT>.Report(error, Category)
        select outcome;

    /// <summary>
    ///     Every refusal and the generic reply are ephemeral on slash, even for a public command. A text command
    ///     answers the way its replies go: publicly, or by DM.
    /// </summary>
    private static Delivery RefusalDelivery(InvocationKind kind, Delivery delivery) =>
        kind is InvocationKind.Slash ? Delivery.Ephemeral : delivery;

    /// <summary>A refusal gets its reasons, a shutdown only a log line, anything else the generic reply.</summary>
    private static Eff<RT, Unit> Respond(
        Invocation invocation,
        Delivery refuseVia,
        CommandOutcome outcome,
        Error error
    ) =>
        outcome switch
        {
            _ when Outcome.IsRefusal(outcome) => Refused(invocation, refuseVia, error),
            CommandOutcome.Cancelled => Log<RT>.Information(
                Category,
                "Command {Command} was cancelled by shutdown",
                invocation.Command
            ),
            _ => Crashed(invocation, refuseVia, outcome, error),
        };

    private static Eff<RT, Unit> Refused(Invocation invocation, Delivery delivery, Error error) =>
        from _ in Log<RT>.Information(
            Category,
            "Command {Command} rejected in guild {GuildId}: {Reason}",
            invocation.Command,
            GuildOf(invocation),
            error.Messages
        )
        from __ in SendRefusal(invocation, delivery, Replies.Refusal(error))
        select unit;

    private const string Category = "Grimoire.Commands";

    private static ulong? GuildOf(Invocation invocation) =>
        invocation.Guild.Map(id => id.Value).ToNullable();

    /// <summary>Sends a refusal or the generic reply. Its failure is only logged: the alert, if any, already went.</summary>
    private static Eff<RT, Unit> SendRefusal(
        Invocation invocation,
        Delivery delivery,
        DiscordEmbed embed
    ) =>
        Boundary<RT>
            .Attempt(Command<RT>.Refuse(delivery, embed))
            .Bind(sent =>
                sent.Match(Eff<RT, Unit>.Pure, error =>
                    IsDirectMessageClosed(delivery, error)
                        ? DirectMessageClosed(invocation, error).Map(_ => unit)
                        : Log<RT>.Warning(
                            Category,
                            Boundary<RT>.ExceptionOf(error),
                            "Could not send the error reply for {Command}: {Reason}",
                            invocation.Command,
                            error.Message
                        )
                )
            );

    /// <summary>
    ///     A DM-only text command finds the member's DMs closed at the defer or at the first reply. Either way it
    ///     answers with the 🔒 reaction instead.
    /// </summary>
    private static bool IsDirectMessageClosed(Delivery delivery, Error error) =>
        delivery is Delivery.DirectMessage
        && Outcome.Classify(error, false) is CommandOutcome.Forbidden;

    private static Eff<RT, CommandOutcome> DirectMessageClosed(
        Invocation invocation,
        Error error
    ) =>
        from _ in Log<RT>.Debug(
            Category,
            "Could not DM the invoker of {Command}: {Reason}",
            invocation.Command,
            error.Message
        )
        from __ in Boundary<RT>.Quietly(
            Command<RT>.React(DeliveryRules.PrivateOnTextEmoji),
            Category,
            "Could not react to the text use of {Command}",
            invocation.Command
        )
        select CommandOutcome.Forbidden;

    /// <summary>An outage or a defect: logged and alerted first, then the reply is sent.</summary>
    private static Eff<RT, Unit> Crashed(
        Invocation invocation,
        Delivery delivery,
        CommandOutcome outcome,
        Error error
    ) =>
        from errorId in Telemetry<RT>.ErrorId
        from _ in Log<RT>.Error(
            Category,
            Boundary<RT>.ExceptionOf(error),
            "Error on Command: [ID {ErrorId}] {InteractionName} ({Outcome}) in guild {GuildId}: {Reason}",
            errorId,
            invocation.Command,
            outcome,
            GuildOf(invocation),
            error.Message
        )
        from __ in Alerts<RT>.Send(
            new Alert
            {
                Severity = AlertSeverity.Urgent,
                Type = Outcome.AlertTypeOf(outcome, AlertType.UnhandledException),
                Discriminator = invocation.Command,
                Message =
                    outcome is CommandOutcome.Unavailable
                        ? $"{invocation.Command} could not reach a dependency [Id `{errorId}`]: {error.Message}"
                        : $"Encountered exception while executing {invocation.Command} [Id `{errorId}`]",
                Exception = Boundary<RT>.ExceptionOf(error),
                Guild = invocation.Guild,
                TraceId = errorId,
            }
        )
        from ___ in SendRefusal(invocation, delivery, Replies.Generic(invocation.Command, errorId))
        select unit;

    private static Eff<RT, CommandOutcome> PrivateOnText(Invocation invocation) =>
        from _ in Log<RT>.Debug(
            Category,
            "Command {Command} is private; reacted to its text use in guild {GuildId}",
            invocation.Command,
            GuildOf(invocation)
        )
        from __ in Boundary<RT>.Quietly(
            Command<RT>.React(DeliveryRules.PrivateOnTextEmoji),
            Category,
            "Could not react to the text use of {Command}",
            invocation.Command
        )
        select CommandOutcome.PrivateOnText;

    /// <summary>
    ///     The module gate: before validation, so a disabled module's command says so whatever its input, and before
    ///     the defer, so the refusal is the initial response. A failed lookup is a failure like any other: the generic
    ///     reply and an alert. A gated command run outside a guild is a defect.
    /// </summary>
    private static Eff<RT, CommandOutcome> Gate<TRead, TIn>(
        Invocation invocation,
        Delivery delivery,
        Option<Module> gate,
        Func<Invocation, Eff<RT, TRead>> read,
        Func<Invocation, TRead, Validation<Error, TIn>> input,
        Func<Invocation, Delivery, TIn, Eff<RT, CommandOutcome>> finish
    ) =>
        gate.Match(
            None: () => Read(invocation, delivery, read, input, finish),
            Some: module =>
                invocation.Guild.Match(
                    None: () =>
                        Failed(
                            invocation,
                            delivery,
                            Error.New(
                                new InvariantViolationException(
                                    $"{invocation.Command} is gated on a module outside a guild."
                                )
                            )
                        ),
                    Some: guild => GateIn(invocation, delivery, guild, module, read, input, finish)
                )
        );

    /// <summary>The module's switch in the guild: on, the command's reads run; off, it's refused.</summary>
    private static Eff<RT, CommandOutcome> GateIn<TRead, TIn>(
        Invocation invocation,
        Delivery delivery,
        GuildId guild,
        Module module,
        Func<Invocation, Eff<RT, TRead>> read,
        Func<Invocation, TRead, Validation<Error, TIn>> input,
        Func<Invocation, Delivery, TIn, Eff<RT, CommandOutcome>> finish
    ) =>
        Boundary<RT>
            .Attempt(Settings<RT>.IsEnabled(guild, module))
            .Bind(gateRead =>
                gateRead.Match(
                    Fail: error => Failed(invocation, delivery, error),
                    Succ: enabled =>
                        enabled
                            ? Read(invocation, delivery, read, input, finish)
                            : Failed(invocation, delivery, ModuleDisabled)
                )
            );

    /// <summary>
    ///     The command's reads, after the gate and before validation, so a refusal is still the initial response. A
    ///     failed read is answered as any failure.
    /// </summary>
    private static Eff<RT, CommandOutcome> Read<TRead, TIn>(
        Invocation invocation,
        Delivery delivery,
        Func<Invocation, Eff<RT, TRead>> read,
        Func<Invocation, TRead, Validation<Error, TIn>> input,
        Func<Invocation, Delivery, TIn, Eff<RT, CommandOutcome>> finish
    ) =>
        Boundary<RT>
            .Attempt(Eff<RT, Unit>.Pure(unit).Bind(_ => read(invocation)))
            .Bind(result =>
                result.Match(
                    Fail: error => Failed(invocation, delivery, error),
                    Succ: value => Validate(invocation, delivery, value, input, finish)
                )
            );

    private static Eff<RT, CommandOutcome> Validate<TRead, TIn>(
        Invocation invocation,
        Delivery delivery,
        TRead read,
        Func<Invocation, TRead, Validation<Error, TIn>> input,
        Func<Invocation, Delivery, TIn, Eff<RT, CommandOutcome>> finish
    ) =>
        Boundary<RT>
            .Attempt(
                Eff<RT, Validation<Error, TIn>>
                    .Lift(() => input(invocation, read))
                    .Bind(Effect.Validated<RT, TIn>)
            )
            .Bind(valid =>
                valid.Match(
                    Fail: error => Failed(invocation, delivery, error),
                    Succ: value => finish(invocation, delivery, value)
                )
            );

    /// <summary>
    ///     The "finished" line, and past the invocation's <see cref="Invocation.SlowAfterMs" /> a warning and an alert with the
    ///     trace id, inside the root span so the logs carry its trace. Timed from Discord's timestamp to now, the reply
    ///     included. A failure here is only that line lost: never the command's outcome.
    /// </summary>
    private static Eff<RT, Unit> Finished(Invocation invocation, CommandOutcome outcome) =>
        Boundary<RT>
            .Attempt(
                from now in Clock<RT>.UtcNow
                let elapsedMs = (long)(now - invocation.CreatedAt).TotalMilliseconds
                from _ in Log<RT>.Information(
                    Category,
                    "Command {Command} finished with {Outcome} in {DurationMs}ms (Guild {GuildId}){CommandOptions}",
                    invocation.Command,
                    outcome,
                    elapsedMs,
                    GuildOf(invocation),
                    CommandOptions.LogText(invocation.Options)
                )
                from __ in Effect.When(
                    CommandEventRules.IsSlow(elapsedMs, invocation.SlowAfterMs),
                    Slow(invocation, elapsedMs)
                )
                select unit
            )
            .Map(_ => unit);

    private static Eff<RT, Unit> Slow(Invocation invocation, long elapsedMs) =>
        from errorId in Telemetry<RT>.ErrorId
        from _ in Log<RT>.Warning(
            Category,
            None,
            "Slow command {Command} took {DurationMs}ms (Guild {GuildId})",
            invocation.Command,
            elapsedMs,
            GuildOf(invocation)
        )
        from __ in Alerts<RT>.Send(
            new Alert
            {
                Severity = AlertSeverity.Warning,
                Type = AlertType.SlowCommand,
                Discriminator = invocation.Command,
                Message = $"{invocation.Command} took {elapsedMs}ms [Id `{errorId}`]",
                Guild = invocation.Guild,
                TraceId = errorId,
            }
        )
        select unit;

    private static Eff<RT, CommandOutcome> DeferAndAct<TIn>(
        Invocation invocation,
        Delivery delivery,
        TIn value,
        Func<TIn, Eff<RT, Reply>> act
    ) =>
        Boundary<RT>
            .Attempt(Command<RT>.Defer(delivery))
            .Bind(deferred =>
                deferred.Match(
                    Fail: error => DeferFailed(invocation, delivery, error),
                    Succ: _ => Act(invocation, delivery, value, act)
                )
            );

    /// <summary>The act after the defer, and its reply; a failed act is answered as any failure.</summary>
    private static Eff<RT, CommandOutcome> Act<TIn>(
        Invocation invocation,
        Delivery delivery,
        TIn value,
        Func<TIn, Eff<RT, Reply>> act
    ) =>
        Boundary<RT>
            .Attempt(Eff<RT, Unit>.Pure(unit).Bind(_ => act(value)))
            .Bind(acted =>
                acted.Match(
                    Fail: error => Failed(invocation, delivery, error),
                    Succ: reply => Render(invocation, delivery, reply)
                )
            );

    /// <summary>A failed defer leaves nothing to reply to: it's logged and alerted, and the act doesn't run.</summary>
    private static Eff<RT, CommandOutcome> DeferFailed(
        Invocation invocation,
        Delivery delivery,
        Error error
    ) =>
        IsDirectMessageClosed(delivery, error)
            ? DirectMessageClosed(invocation, error)
            : from shuttingDown in Boundary<RT>.ShuttingDown
            let outcome = Outcome.Classify(error, shuttingDown)
            from _ in ReportReplyFailure(invocation, "defer", error)
            select outcome;

    private static Eff<RT, Unit> ReportReplyFailure(
        Invocation invocation,
        string step,
        Error error
    ) =>
        from _ in Log<RT>.Warning(
            Category,
            Boundary<RT>.ExceptionOf(error),
            "Command {Command}: the {Step} failed: {Reason}",
            invocation.Command,
            step,
            error.Message
        )
        from __ in Alerts<RT>.Send(
            new Alert
            {
                Severity = AlertSeverity.Warning,
                Type = AlertType.CommandReplyFailure,
                Discriminator = invocation.Command,
                Message = $"{invocation.Command}: the {step} failed: {error.Message}",
                Exception = Boundary<RT>.ExceptionOf(error),
                Guild = invocation.Guild,
            }
        )
        from ___ in BotRefusals<RT>.Report(error, Category)
        select unit;

    /// <summary>Sends the reply, then posts the log. A failed reply is reported, never retried.</summary>
    private static Eff<RT, CommandOutcome> Render(
        Invocation invocation,
        Delivery delivery,
        Reply reply
    ) =>
        Boundary<RT>
            .Attempt(Send(delivery, reply))
            .Bind(sent =>
                sent.Match(
                    Fail: error =>
                        IsDirectMessageClosed(delivery, error)
                            ? DirectMessageClosed(invocation, error)
                            : ReportReplyFailure(invocation, "reply", error)
                                .Map(_ => CommandOutcome.Success),
                    Succ: _ =>
                        ReplyLogs<RT>.Post(reply.Log, error =>
                            ReportReplyFailure(invocation, "guild log post", error)
                        )
                )
            );

    private static Eff<RT, Unit> Send(Delivery delivery, Reply reply) =>
        reply.Body.Match(
            body => Command<RT>.ReplyMessage(delivery, body),
            () => Command<RT>.Reply(delivery, reply.Embed, reply.FollowUps, reply.File)
        );

    /// <summary>
    ///     A command whose first response opens something, a modal or a message with components, instead of a reply:
    ///     the same privacy, gate, read and validation, then <paramref name="open" /> with no defer. A modal is always
    ///     the first response; a failure after the opening is refused as before the defer.
    /// </summary>
    public static Eff<RT, CommandOutcome> Open<TRead, TIn>(
        Invocation invocation,
        Eff<RT, Privacy> privacy,
        Func<Invocation, Eff<RT, TRead>> read,
        Func<Invocation, TRead, Validation<Error, TIn>> input,
        Func<TIn, Eff<RT, Opening>> open,
        Option<Module> gate = default
    ) =>
        Traced(invocation, privacy, gate, read, input, (valid, delivery, value) =>
            ActAndOpen(valid, delivery, value, open)
        );

    /// <summary>
    ///     The act, then its opening as the first response. A failure is refused as the initial response; a failed
    ///     opening is reported, never retried.
    /// </summary>
    private static Eff<RT, CommandOutcome> ActAndOpen<TIn>(
        Invocation invocation,
        Delivery delivery,
        TIn value,
        Func<TIn, Eff<RT, Opening>> open
    ) =>
        Boundary<RT>
            .Attempt(Eff<RT, Unit>.Pure(unit).Bind(_ => open(value)))
            .Bind(acted =>
                acted.Match(
                    Fail: error => Failed(invocation, delivery, error),
                    Succ: opening => SendOpening(invocation, opening)
                )
            );

    /// <summary>The opening as the first response. A failed opening is reported; the command still succeeded.</summary>
    private static Eff<RT, CommandOutcome> SendOpening(Invocation invocation, Opening opening) =>
        Boundary<RT>
            .Attempt(Command<RT>.Open(opening))
            .Bind(sent =>
                sent.Match(
                    Fail: error =>
                        ReportReplyFailure(invocation, "opening", error)
                            .Map(_ => CommandOutcome.Success),
                    Succ: _ => Eff<RT, CommandOutcome>.Pure(CommandOutcome.Success)
                )
            );
}

/// <summary>What every command's boundary shares, whatever its runtime.</summary>
public static class CommandBoundary
{
    /// <summary>
    ///     A command taking longer than this in total, deferred or not, raises a slow-command warning, unless it
    ///     carries <see cref="SlowAfterAttribute" />.
    /// </summary>
    public const long SlowCommandMs = 2000;

    /// <summary>What a ported command or interaction whose module is off is refused with. No guild issue.</summary>
    public static readonly Forbidden ModuleDisabled = new(
        "This module is disabled in this server."
    );
}
