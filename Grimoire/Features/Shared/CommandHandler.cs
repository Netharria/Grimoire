// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Security.Cryptography;
using System.Text;
using DSharpPlus.Commands.EventArgs;
using DSharpPlus.Commands.Exceptions;
using DSharpPlus.Commands.Processors.TextCommands;
using DSharpPlus.Commands.Trees;
using DSharpPlus.Exceptions;
using EntityFramework.Exceptions.Common;
using Grimoire.Features.Shared.Alerts;
using Grimoire.Features.Shared.GuildIssues;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Telemetry;
using Microsoft.Extensions.DependencyInjection;
using LanguageExt;
using Microsoft.Extensions.Logging;

namespace Grimoire.Features.Shared;

public sealed partial class CommandHandler(IServiceProvider services, ILogger<CommandHandler> logger)
    : IClientErrorHandler
{
    /// <summary>A command taking longer than this in total, deferred or not, raises a slow-command warning.</summary>
    private const long SlowCommandThresholdMs = CommandBoundary.SlowCommandMs;

    public ValueTask HandleEventHandlerError(string name, Exception exception, Delegate invokedDelegate,
        object sender,
        object args)
    {
        LogEventHandlerError(logger, exception, name);
        SendErrorAlert(services, name, exception);
        return ValueTask.CompletedTask;
    }

    public ValueTask HandleGatewayError(Exception exception)
    {
        LogGatewayError(logger, exception);
        Alert(services, new Alert
        {
            Severity = AlertSeverity.Warning,
            Type = AlertType.GatewayError,
            Message = exception.Message,
            Exception = exception
        });
        return ValueTask.CompletedTask;
    }

    [LoggerMessage(LogLevel.Error, "Unhandled exception in event handler {HandlerName}")]
    private static partial void LogEventHandlerError(ILogger logger, Exception exception, string handlerName);

    [LoggerMessage(LogLevel.Error, "Gateway error")]
    private static partial void LogGatewayError(ILogger logger, Exception exception);

    private static void BuildCommandLogAsync(StringBuilder builder,
        IReadOnlyDictionary<CommandParameter, object?> commandParameters)
    {
        foreach (var commandParameter in commandParameters)
            builder.Append(commandParameter.Key.Name).Append(' ')
                .Append('\'').Append(commandParameter.Value).Append("' ");
    }

    /// <summary>Raises the alert through the alert capability. Never fails or waits.</summary>
    private static void Alert(IServiceProvider services, Alert alert)
        => services.GetRequiredService<IAlertIO>().Send(alert).Run();

    private static void SendErrorAlert(IServiceProvider services, string action, Exception exception,
        Option<string> errorId = default, Option<GuildId> guild = default)
        => Alert(services, new Alert
        {
            Severity = exception is NullReferenceException or UniqueConstraintException or NotFoundException
                ? AlertSeverity.Warning
                : AlertSeverity.Urgent,
            Type = AlertType.UnhandledException,
            Discriminator = action,
            Message = errorId.Match(
                id => $"Encountered exception while executing {action} [Id `{id}`]",
                () => $"Encountered exception while executing {action}"),
            Exception = exception,
            Guild = guild
        });

    public static async Task HandleEventAsync(DiscordClient sender, CommandErroredEventArgs args)
    {
        switch (args.Exception)
        {
            case UnauthorizedException:
                LogCommandOutcome(sender, args.Context, CommandOutcome.BotMissingPermissions);
                if (args.Context.Guild is { } refusedIn)
                    sender.ServiceProvider.GetRequiredService<IGuildIssueIO>()
                        .Report(GuildIssueCatalog.BotMissingPermissions(new GuildId(refusedIn.Id),
                            args.Context.Command.FullName))
                        .Run();
                var (summary, fix) = GuildIssueCatalog.MissingPermissionText(args.Context.Command.FullName);
                await SendOrEditMessageAsync(args, new DiscordEmbedBuilder()
                    .WithColor(GrimoireColor.Yellow)
                    .WithDescription($"{summary}\n**Suggested fix:** {fix}"));
                return;
            case ChecksFailedException checksFailedException:
                LogCommandOutcome(sender, args.Context, CommandOutcome.CheckFailed);
                await SendOrEditMessageAsync(args, new DiscordEmbedBuilder()
                    .WithColor(GrimoireColor.Yellow)
                    .WithDescription(string.Join('\n',
                        checksFailedException
                            .Errors
                            .Select(error => error.ErrorMessage)
                            .Distinct()
                            .ToArray())));
                return;
            case ArgumentParseException argumentParseException:
                LogCommandOutcome(sender, args.Context, CommandOutcome.ParseError);
                await SendOrEditMessageAsync(args, new DiscordEmbedBuilder()
                    .WithColor(GrimoireColor.Yellow)
                    .WithDescription(argumentParseException.Message));
                return;
        }

        RecordDuration(sender, args.Context, CommandOutcome.Defect);
        var errorHexString = RandomNumberGenerator.GetHexString(10);
        var commandOptions = args.Context.Arguments;
        var log = new StringBuilder();
        BuildCommandLogAsync(log.Append(' '), commandOptions);
        LogCommandError(sender.Logger,
            args.Exception,
            errorHexString,
            args.Context.Command.FullName,
            log.ToString(),
            args.Context.Guild?.Id,
            GetElapsedMilliseconds(args.Context));

        SendErrorAlert(sender.ServiceProvider, args.Context.Command.FullName, args.Exception, errorHexString,
            Optional(args.Context.Guild).Map(guild => new GuildId(guild.Id)));
        await SendOrEditMessageAsync(args, new DiscordEmbedBuilder()
            .WithColor(GrimoireColor.Yellow)
            .WithDescription(
                $"Encountered exception while executing {args.Context.Command.FullName} [ID {errorHexString}]"));
    }

    private static async Task SendOrEditMessageAsync(CommandErroredEventArgs args, DiscordEmbedBuilder embed)
    {
        if (args.Context.FollowupMessages.Count > 0)
            await args.Context.EditResponseAsync(embed);
        else if (args.Context is SlashCommandContext slashContext)
            await slashContext.RespondAsync(embed, true);
        else
            await args.Context.RespondAsync(embed);
    }

    [LoggerMessage(LogLevel.Error, "Error on Command: [ID {ErrorId}] {InteractionName}{InteractionOptions}")]
    static partial void LogCommandError(ILogger logger, Exception ex, string errorId,
        string interactionName, string interactionOptions, ulong? guildId, long durationMs);

    /// <summary>
    ///     Every command's duration. The "finished" line and the slow-command warning only for a command whose
    ///     boundary didn't write them inside its span: an unported command, or a run whose boundary itself failed.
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

    private static void LogCommandOutcome(DiscordClient sender, CommandContext context, CommandOutcome outcome)
    {
        var options = new StringBuilder();
        // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
        if (context.Arguments.Count > 0)
            BuildCommandLogAsync(options.Append(' '), context.Arguments);

        var durationMs = GetElapsedMilliseconds(context);
        var guildId = context.Guild?.Id;
        var command = context.Command.FullName;
        RecordDuration(sender, context, outcome);

        LogCommandFinished(sender.Logger, command, outcome, durationMs, guildId, options.ToString());
        if (durationMs > SlowCommandThresholdMs)
        {
            LogSlowCommand(sender.Logger, command, durationMs, guildId);
            Alert(sender.ServiceProvider, new Alert
            {
                Severity = AlertSeverity.Warning,
                Type = AlertType.SlowCommand,
                Discriminator = command,
                Message = $"{command} took {durationMs}ms",
                Guild = Optional(guildId).Map(id => new GuildId(id))
            });
        }
    }

    /// <summary>
    ///     Records <c>grimoire.command.duration</c> for every command, timed as the "finished" line is: from Discord's
    ///     timestamp.
    /// </summary>
    private static void RecordDuration(DiscordClient sender, CommandContext context, CommandOutcome outcome)
    {
        var elapsedMs = GetElapsedMilliseconds(context);
        if (elapsedMs >= 0)
            sender.ServiceProvider.GetService<GrimoireMetrics>()?.RecordCommand(context.Command.FullName,
                context is SlashCommandContext ? "slash" : "text", outcome.ToString(),
                TimeSpan.FromMilliseconds(elapsedMs));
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
            _ => (DateTimeOffset?)null
        };
        return createdAt is { } value ? (long)(DateTimeOffset.UtcNow - value).TotalMilliseconds : -1;
    }

    [LoggerMessage(LogLevel.Information,
        "Command {Command} finished with {Outcome} in {DurationMs}ms (Guild {GuildId}){CommandOptions}")]
    static partial void LogCommandFinished(ILogger logger, string command, CommandOutcome outcome, long durationMs,
        ulong? guildId, string commandOptions);

    [LoggerMessage(LogLevel.Warning, "Slow command {Command} took {DurationMs}ms (Guild {GuildId})")]
    static partial void LogSlowCommand(ILogger logger, string command, long durationMs, ulong? guildId);
}
