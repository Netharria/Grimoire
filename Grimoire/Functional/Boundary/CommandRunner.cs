// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Runtime.CompilerServices;
using DSharpPlus.Commands.Processors.TextCommands;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using LanguageExt;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Unit = LanguageExt.Unit;

namespace Grimoire.Functional.Boundary;

/// <summary>
///     Where a command's effect meets DSharpPlus. The <c>[Command]</c> method hands over its input and act steps;
///     nothing runs until this class runs them. It never throws to DSharpPlus: <c>CommandErrored</c> is only raised
///     for failures before the command method runs, such as checks and converters.
/// </summary>
public sealed partial class CommandRunner(
    GrimoireEnv env,
    IHostApplicationLifetime lifetime,
    ILogger<CommandRunner> logger
)
{
    /// <summary>
    ///     A moderator or admin command that opens something: as a slash command, <paramref name="open" /> as
    ///     <see
    ///         cref="Open{TIn}(SlashCommandContext, Func{Invocation, ModeratorCallInput, Validation{Error, TIn}}, Func{TIn, Eff{CommandRuntime, Opening}})" />
    ///     ;
    ///     as text, which can't open a modal or a private message, <paramref name="launcher" />'s public reply, whose
    ///     button opens it.
    /// </summary>
    public Task Open<TIn>(
        CommandContext ctx,
        Func<Invocation, ModeratorCallInput, Validation<Error, TIn>> input,
        Func<TIn, Eff<CommandRuntime, Opening>> open,
        Func<TIn, Reply> launcher
    ) =>
        ctx is SlashCommandContext slash
            ? this.Open(slash, input, open)
            : this.Run(ctx, input, value => Eff<CommandRuntime, Reply>.Pure(launcher(value)));

    /// <summary>A command whose privacy is static: <see cref="PrivateReplyAttribute" />, or public without it.</summary>
    public Task Run<TIn>(
        CommandContext ctx,
        Func<Invocation, Validation<Error, TIn>> input,
        Func<TIn, Eff<CommandRuntime, Reply>> act
    ) => this.Execute(ctx, _ => Eff<CommandRuntime, Privacy>.Pure(StaticPrivacy(ctx)), input, act);

    private Task Execute<TIn>(
        CommandContext ctx,
        Func<Invocation, Eff<CommandRuntime, Privacy>> privacy,
        Func<Invocation, Validation<Error, TIn>> input,
        Func<TIn, Eff<CommandRuntime, Reply>> act
    ) =>
        this.Execute(
            ctx,
            privacy,
            _ => Eff<CommandRuntime, Unit>.Pure(unit),
            (invocation, _) => input(invocation),
            act
        );

    /// <summary>
    ///     A moderator or admin slash command whose first response opens something, a modal or an ephemeral message
    ///     with components, instead of a reply: read and validated as
    ///     <see
    ///         cref="Run{TIn}(CommandContext,
    ///     Func{Invocation, ModeratorCallInput, Validation{Error, TIn}}, Func{TIn, Eff{CommandRuntime, Reply}})" />
    ///     ,
    ///     then <paramref name="open" /> runs with no defer.
    /// </summary>
    public Task Open<TIn>(
        SlashCommandContext ctx,
        Func<Invocation, ModeratorCallInput, Validation<Error, TIn>> input,
        Func<TIn, Eff<CommandRuntime, Opening>> open
    )
    {
        var invocation = InvocationOf(ctx);
        return this.Execute(
            ctx,
            invocation,
            CommandBoundary<CommandRuntime>.Open(
                invocation,
                Eff<CommandRuntime, Privacy>.Pure(StaticPrivacy(ctx)),
                valid =>
                    ModeratorCallRead<CommandRuntime>.Of(
                        valid,
                        Optional(ctx.Member).Map(MemberSnapshot.From)
                    ),
                input,
                open,
                ModuleGateAttribute.Of(ctx.Command)
            )
        );
    }

    internal static Privacy StaticPrivacy(CommandContext ctx) =>
        ctx.Command.Attributes.OfType<PrivateReplyAttribute>().FirstOrDefault()?.Privacy
        ?? Privacy.Public;

    /// <summary>
    ///     A command whose privacy depends on data. <paramref name="privacy" /> is read before validation, so a
    ///     private command run as text can refuse to run at all. Such a command doesn't carry the attribute.
    /// </summary>
    public Task Run<TIn>(
        CommandContext ctx,
        Func<Invocation, Eff<CommandRuntime, Privacy>> privacy,
        Func<Invocation, Validation<Error, TIn>> input,
        Func<TIn, Eff<CommandRuntime, Reply>> act
    ) => this.Execute(ctx, privacy, input, act);

    /// <summary>
    ///     A moderator or admin command: after the module gate, the server and the bot are read through DSharpPlus's
    ///     lookups (cache first), and with the invoker the interaction or message carried, handed to
    ///     <paramref name="input" /> as the <see cref="ModeratorCallInput" />.
    /// </summary>
    public Task Run<TIn>(
        CommandContext ctx,
        Func<Invocation, ModeratorCallInput, Validation<Error, TIn>> input,
        Func<TIn, Eff<CommandRuntime, Reply>> act
    ) =>
        this.Execute(
            ctx,
            _ => Eff<CommandRuntime, Privacy>.Pure(StaticPrivacy(ctx)),
            invocation =>
                ModeratorCallRead<CommandRuntime>.Of(
                    invocation,
                    Optional(ctx.Member).Map(MemberSnapshot.From)
                ),
            input,
            act
        );

    private Task Execute<TRead, TIn>(
        CommandContext ctx,
        Func<Invocation, Eff<CommandRuntime, Privacy>> privacy,
        Func<Invocation, Eff<CommandRuntime, TRead>> read,
        Func<Invocation, TRead, Validation<Error, TIn>> input,
        Func<TIn, Eff<CommandRuntime, Reply>> act
    )
    {
        var invocation = InvocationOf(ctx);
        return this.Execute(
            ctx,
            invocation,
            CommandBoundary<CommandRuntime>.Run(
                invocation,
                Eff<CommandRuntime, Unit>.Pure(unit).Bind(_ => privacy(invocation)),
                read,
                input,
                act,
                ModuleGateAttribute.Of(ctx.Command)
            )
        );
    }

    private async Task Execute(
        CommandContext ctx,
        Invocation invocation,
        Eff<CommandRuntime, CommandOutcome> effect
    )
    {
        using var linkedEnvIO = LinkedEnvIO.To(lifetime.ApplicationStopping);
        var envIO = linkedEnvIO.Env;
        var result = await effect.RunAsync(new CommandRuntime(env, new LiveCommandIO(ctx)), envIO);

        var (outcome, finishedLogged) = result.Match(
            done => (done, true),
            error =>
            {
                LogBoundaryFailed(
                    logger,
                    Boundary<CommandRuntime>.ExceptionOf(error).OrNull(),
                    invocation.Command,
                    error.Message
                );
                return (
                    Outcome.Classify(error, lifetime.ApplicationStopping.IsCancellationRequested),
                    false
                );
            }
        );
        CommandOutcomes.Record(ctx, outcome, finishedLogged);
    }

    /// <summary>A command with nothing to validate.</summary>
    public Task Run(CommandContext ctx, Func<Invocation, Eff<CommandRuntime, Reply>> act) =>
        this.Execute(
            ctx,
            _ => Eff<CommandRuntime, Privacy>.Pure(StaticPrivacy(ctx)),
            invocation => Success<Error, Invocation>(invocation),
            act
        );

    internal static Invocation InvocationOf(CommandContext ctx) =>
        new(
            ctx.Command.FullName,
            ctx is SlashCommandContext ? InvocationKind.Slash : InvocationKind.Text,
            Optional(ctx.Guild).Map(guild => guild.GetGuildId()),
            ctx.GetChannelId(),
            ctx.User.GetUserId(),
            ctx.Member?.Permissions ?? DiscordPermissions.None,
            ctx switch
            {
                SlashCommandContext slash => slash.Interaction.CreationTimestamp,
                TextCommandContext text => text.Message.CreationTimestamp,
                _ => DateTimeOffset.UtcNow,
            }
        )
        {
            Options = CommandOptions.Of(
                ctx.Arguments.Select(argument => (argument.Key.Name, argument.Value))
            ),
            SlowAfterMs = SlowAfterAttribute.Of(ctx.Command),
        };

    [LoggerMessage(
        LogLevel.Error,
        "The command boundary for {Command} failed without reporting: {Reason}"
    )]
    private static partial void LogBoundaryFailed(
        ILogger logger,
        Exception? exception,
        string command,
        string reason
    );
}

/// <summary>
///     The outcome of each run through <see cref="CommandRunner" />, for <c>CommandEvents</c>, which DSharpPlus calls
///     after the command method returns. Entries go with their context.
/// </summary>
public static class CommandOutcomes
{
    private static readonly ConditionalWeakTable<
        CommandContext,
        StrongBox<(CommandOutcome Outcome, bool Logged)>
    > _outcomes = [];

    /// <summary>
    ///     <paramref name="finishedLogged" />: the boundary wrote the "finished" line inside the command's span, so
    ///     <c>CommandEvents</c> doesn't.
    /// </summary>
    internal static void Record(CommandContext ctx, CommandOutcome outcome, bool finishedLogged) =>
        _outcomes.AddOrUpdate(
            ctx,
            new StrongBox<(CommandOutcome, bool)>((outcome, finishedLogged))
        );

    /// <summary>The recorded outcome; <c>Success</c> for a command that doesn't use the runner.</summary>
    public static CommandOutcome Of(CommandContext ctx) =>
        _outcomes.TryGetValue(ctx, out var box) ? box.Value.Outcome : CommandOutcome.Success;

    /// <summary>Whether the boundary already wrote the command's "finished" line.</summary>
    public static bool FinishedLogged(CommandContext ctx) =>
        _outcomes.TryGetValue(ctx, out var box) && box.Value.Logged;
}
