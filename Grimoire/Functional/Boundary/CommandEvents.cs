// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Security.Cryptography;
using DSharpPlus.Commands.EventArgs;
using DSharpPlus.Commands.Exceptions;
using DSharpPlus.Commands.Processors.TextCommands;
using DSharpPlus.Exceptions;
using Grimoire.Features.Shared.Alerts;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Telemetry;
using LanguageExt;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Grimoire.Functional.Boundary;

/// <summary>
///     DSharpPlus's command events: a failed command's reply, log and alert, and every command's duration and outcome
///     line.
/// </summary>
public static partial class CommandEvents
{
    public static async Task HandleEventAsync(DiscordClient sender, CommandErroredEventArgs args)
    {
        switch (args.Exception)
        {
            case UnauthorizedException:
                LogCommandOutcome(sender, args.Context, CommandOutcome.BotMissingPermissions);
                if (args.Context.Guild is { } refusedIn)
                    sender
                        .ServiceProvider.GetRequiredService<IGuildIssueIO>()
                        .Report(
                            GuildIssueCatalog.BotMissingPermissions(
                                new GuildId(refusedIn.Id),
                                args.Context.Command.FullName
                            )
                        )
                        .Run();
                var (summary, fix) = GuildIssueCatalog.MissingPermissionText(
                    args.Context.Command.FullName
                );
                await SendOrEditMessageAsync(
                    args,
                    new DiscordEmbedBuilder()
                        .WithColor(GrimoireColor.Yellow)
                        .WithDescription(CommandEventRules.MissingPermissionText(summary, fix))
                );
                return;
            case ChecksFailedException checksFailedException:
                LogCommandOutcome(sender, args.Context, CommandOutcome.CheckFailed);
                await SendOrEditMessageAsync(
                    args,
                    new DiscordEmbedBuilder()
                        .WithColor(GrimoireColor.Yellow)
                        .WithDescription(
                            CommandEventRules.ChecksFailedText(
                                checksFailedException.Errors.Select(error => error.ErrorMessage)
                            )
                        )
                );
                return;
            case ArgumentParseException argumentParseException:
                LogCommandOutcome(sender, args.Context, CommandOutcome.ParseError);
                await SendOrEditMessageAsync(
                    args,
                    new DiscordEmbedBuilder()
                        .WithColor(GrimoireColor.Yellow)
                        .WithDescription(argumentParseException.Message)
                );
                return;
        }

        RecordDuration(sender, args.Context, CommandOutcome.Defect);
        var errorHexString = RandomNumberGenerator.GetHexString(10);
        LogCommandError(
            sender.Logger,
            args.Exception,
            errorHexString,
            args.Context.Command.FullName,
            ArgumentLine(args.Context),
            args.Context.Guild?.Id,
            GetElapsedMilliseconds(args.Context)
        );

        ErrorAlerts.Send(
            sender.ServiceProvider,
            args.Context.Command.FullName,
            args.Exception,
            errorHexString,
            Optional(args.Context.Guild).Map(guild => new GuildId(guild.Id))
        );
        await SendOrEditMessageAsync(
            args,
            new DiscordEmbedBuilder()
                .WithColor(GrimoireColor.Yellow)
                .WithDescription(
                    CommandEventRules.ErrorText(args.Context.Command.FullName, errorHexString)
                )
        );
    }

    private static async Task SendOrEditMessageAsync(
        CommandErroredEventArgs args,
        DiscordEmbedBuilder embed
    )
    {
        if (args.Context.FollowupMessages.Count > 0)
            await args.Context.EditResponseAsync(embed);
        else if (args.Context is SlashCommandContext slashContext)
            await slashContext.RespondAsync(embed, true);
        else
            await args.Context.RespondAsync(embed);
    }

    [LoggerMessage(
        LogLevel.Error,
        "Error on Command: [ID {ErrorId}] {InteractionName}{InteractionOptions}"
    )]
    static partial void LogCommandError(
        ILogger logger,
        Exception ex,
        string errorId,
        string interactionName,
        string interactionOptions,
        ulong? guildId,
        long durationMs
    );

    /// <summary>
    ///     Every command's duration. The "finished" line and the slow-command warning only for a command whose
    ///     boundary didn't write them inside its span: a run whose boundary itself failed.
    /// </summary>
    public static Task HandleEventAsync(DiscordClient sender, CommandExecutedEventArgs args)
    {
        var outcome = CommandOutcomes.Of(args.Context);
        if (CommandOutcomes.FinishedLogged(args.Context))
            RecordDuration(sender, args.Context, outcome);
        else
            LogCommandOutcome(sender, args.Context, outcome);
        return Task.CompletedTask;
    }

    private static void LogCommandOutcome(
        DiscordClient sender,
        CommandContext context,
        CommandOutcome outcome
    )
    {
        var durationMs = GetElapsedMilliseconds(context);
        var guildId = context.Guild?.Id;
        var command = context.Command.FullName;
        RecordDuration(sender, context, outcome);

        LogCommandFinished(
            sender.Logger,
            command,
            outcome,
            durationMs,
            guildId,
            ArgumentLine(context)
        );
        if (CommandEventRules.IsSlow(durationMs, SlowAfterAttribute.Of(context.Command)))
        {
            LogSlowCommand(sender.Logger, command, durationMs, guildId);
            ErrorAlerts.Raise(
                sender.ServiceProvider,
                CommandEventRules.SlowAlert(
                    command,
                    durationMs,
                    Optional(guildId).Map(id => new GuildId(id))
                )
            );
        }
    }

    /// <summary>
    ///     Records <c>grimoire.command.duration</c> for every command, timed as the "finished" line is: from Discord's
    ///     timestamp.
    /// </summary>
    private static void RecordDuration(
        DiscordClient sender,
        CommandContext context,
        CommandOutcome outcome
    )
    {
        var metrics = sender.ServiceProvider.GetService<GrimoireMetrics>();
        CommandEventRules
            .Duration(GetElapsedMilliseconds(context))
            .Iter(duration =>
                metrics?.RecordCommand(
                    context.Command.FullName,
                    CommandEventRules.Kind(context is SlashCommandContext),
                    outcome.ToString(),
                    duration
                )
            );
    }

    /// <summary>
    ///     Milliseconds since Discord created the interaction or message, gateway delay included; -1 when unknown.
    /// </summary>
    private static long GetElapsedMilliseconds(CommandContext context)
    {
        var createdAt = context switch
        {
            SlashCommandContext slash => slash.Interaction.CreationTimestamp,
            TextCommandContext text => text.Message.CreationTimestamp,
            _ => (DateTimeOffset?)null,
        };
        return CommandEventRules.ElapsedMs(createdAt, DateTimeOffset.UtcNow);
    }

    [LoggerMessage(
        LogLevel.Information,
        "Command {Command} finished with {Outcome} in {DurationMs}ms (Guild {GuildId}){CommandOptions}"
    )]
    static partial void LogCommandFinished(
        ILogger logger,
        string command,
        CommandOutcome outcome,
        long durationMs,
        ulong? guildId,
        string commandOptions
    );

    [LoggerMessage(
        LogLevel.Warning,
        "Slow command {Command} took {DurationMs}ms (Guild {GuildId})"
    )]
    static partial void LogSlowCommand(
        ILogger logger,
        string command,
        long durationMs,
        ulong? guildId
    );

    private static string ArgumentLine(CommandContext context) =>
        CommandEventRules.ArgumentLine(
            context.Arguments.Select(argument => (argument.Key.Name, argument.Value))
        );
}
