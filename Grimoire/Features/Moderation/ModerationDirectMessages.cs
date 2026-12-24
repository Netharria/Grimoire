// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Alerts;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Moderation;

/// <summary>
///     Tells a user about a moderation action taken against them. Shared by the ported moderation commands, the
///     processors and the spam filter.
/// </summary>
public static class ModerationDirectMessages<RT>
    where RT : Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, IAlertIO>
{
    /// <summary>
    ///     DMs <paramref name="target" /> when they're a member and not a bot. Never retried, and never fails, except
    ///     when the bot is shutting down: every other failure becomes a case, logged by how serious it is.
    /// </summary>
    /// <param name="action">The action's name, lower case ("warn"), for the log line and the alert.</param>
    public static Eff<RT, DirectMessageOutcome> Send(
        string action,
        GuildId guild,
        UserSnapshot target,
        Option<MemberSnapshot> member,
        DiscordEmbed embed
    ) =>
        target.IsBot ? Eff<RT, DirectMessageOutcome>.Pure(new DirectMessageOutcome.Bot())
        : member.IsNone ? Eff<RT, DirectMessageOutcome>.Pure(new DirectMessageOutcome.NotInServer())
        : Boundary<RT>
            .Attempt(
                Discord<RT>.SendDirectMessage(
                    target.Id,
                    new DiscordMessageBuilder().AddEmbed(embed)
                )
            )
            .Bind(sent =>
                sent.Match(
                    _ => Eff<RT, DirectMessageOutcome>.Pure(new DirectMessageOutcome.Sent()),
                    error => NotSent(action, guild, error)
                )
            );

    private static Eff<RT, DirectMessageOutcome> NotSent(
        string action,
        GuildId guild,
        Error error
    ) =>
        Boundary<RT>.ShuttingDown.Bind(shuttingDown =>
            Outcome.Classify(error, shuttingDown) switch
            {
                CommandOutcome.Cancelled => Eff<RT, DirectMessageOutcome>.Fail(error),
                CommandOutcome.Forbidden => Log<RT>
                    .Debug(
                        Category,
                        "Could not DM the {Action} details in guild {GuildId}: {Reason}",
                        action,
                        guild.Value,
                        error.Message
                    )
                    .Map(_ => new DirectMessageOutcome.Refused().As()),
                CommandOutcome.Defect => from _ in Log<RT>.Error(
                    Category,
                    Boundary<RT>.ExceptionOf(error),
                    "Could not DM the {Action} details in guild {GuildId} ({Outcome}): {Reason}",
                    action,
                    guild.Value,
                    CommandOutcome.Defect,
                    error.Message
                )
                from __ in Alerts<RT>.Send(
                    new Alert
                    {
                        Severity = AlertSeverity.Warning,
                        Type = AlertType.ModerationDirectMessageFailure,
                        Discriminator = action,
                        Message = $"Could not DM the {action} details: {error.Message}",
                        Exception = Boundary<RT>.ExceptionOf(error),
                        Guild = guild,
                    }
                )
                select new DirectMessageOutcome.Failed().As(),
                var outcome => Log<RT>
                    .Warning(
                        Category,
                        Boundary<RT>.ExceptionOf(error),
                        "Could not DM the {Action} details in guild {GuildId} ({Outcome}): {Reason}",
                        action,
                        guild.Value,
                        outcome,
                        error.Message
                    )
                    .Map(_ => new DirectMessageOutcome.Failed().As()),
            }
        );

    private const string Category = "Grimoire.Moderation";
}

/// <summary>
///     What happened to a moderation DM. Never a failure: the action has already happened. Carries no wording: each
///     command's embed words it.
/// </summary>
public closed record DirectMessageOutcome
{
    public sealed record Sent : DirectMessageOutcome;

    /// <summary>The user isn't in the server, so no DM was tried.</summary>
    public sealed record NotInServer : DirectMessageOutcome;

    /// <summary>The user is a bot, so no DM was tried.</summary>
    public sealed record Bot : DirectMessageOutcome;

    /// <summary>Discord refused (<c>Forbidden</c>): the user's DMs are closed, or they share no server with the bot.</summary>
    public sealed record Refused : DirectMessageOutcome;

    /// <summary>Anything else: an outage or a defect. Logged; the action stands.</summary>
    public sealed record Failed : DirectMessageOutcome;

    /// <summary>This case as a <see cref="DirectMessageOutcome" />.</summary>
    public DirectMessageOutcome As() => this;
}
