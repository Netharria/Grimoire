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
using Grimoire.Functional.Telemetry;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation;

/// <summary>
///     What happened to a moderation DM (spec 3.2, section 3.4). Never a failure: the action has already happened.
///     Carries no wording: each command's embed words it (DD-10's rule).
/// </summary>
public abstract record DirectMessageOutcome
{
    private DirectMessageOutcome()
    {
    }

    public sealed record Sent : DirectMessageOutcome;

    /// <summary>The user isn't in the server, so no DM was tried (MOD-59).</summary>
    public sealed record NotInServer : DirectMessageOutcome;

    /// <summary>Bots can't receive DMs from bots, so none was tried (M-1).</summary>
    public sealed record Bot : DirectMessageOutcome;

    /// <summary>Discord refused (<c>Forbidden</c>): the user's DMs are closed, or they share no server with the bot.</summary>
    public sealed record Refused : DirectMessageOutcome;

    /// <summary>Anything else: an outage or a defect. Logged; the action stands.</summary>
    public sealed record Failed : DirectMessageOutcome;
}

/// <summary>
///     Tells a user about a moderation action taken against them (spec 3.2, section 3.4). Shared by the moderation
///     commands as they're ported (3.3–3.5). Unported commands use <c>ModerationDirectMessage</c> until then.
/// </summary>
public static class ModerationDirectMessages<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ILogIO>, Has<Eff<RT>, IAlertIO>
{
    private const string Category = "Grimoire.Moderation";

    /// <summary>
    ///     DMs <paramref name="target" /> when they're a member and not a bot. Never retried (Q25), and never fails,
    ///     except when the bot is shutting down: every other failure becomes a case, logged by how serious it is.
    /// </summary>
    /// <param name="action">The action's name, lower case ("warn"), for the log line and the alert.</param>
    public static Eff<RT, DirectMessageOutcome> Send(string action, GuildId guild, UserSnapshot target,
        Option<MemberSnapshot> member, DiscordEmbed embed) =>
        target.IsBot
            ? Eff<RT, DirectMessageOutcome>.Pure(new DirectMessageOutcome.Bot())
            : member.IsNone
                ? Eff<RT, DirectMessageOutcome>.Pure(new DirectMessageOutcome.NotInServer())
                : Boundary<RT>.Attempt(Discord<RT>.SendDirectMessage(target.Id, new DiscordMessageBuilder().AddEmbed(embed)))
                    .Bind(sent => sent.Match(
                        Succ: _ => Eff<RT, DirectMessageOutcome>.Pure(new DirectMessageOutcome.Sent()),
                        Fail: error => NotSent(action, guild, error)));

    private static Eff<RT, DirectMessageOutcome> NotSent(string action, GuildId guild, Error error) =>
        Boundary<RT>.ShuttingDown.Bind(shuttingDown => Outcome.Classify(error, shuttingDown) switch
        {
            CommandOutcome.Cancelled => Eff<RT, DirectMessageOutcome>.Fail(error),
            CommandOutcome.Forbidden =>
                Log<RT>.Debug(Category, "Could not DM the {Action} details in guild {GuildId}: {Reason}", action,
                        guild.Value, error.Message)
                    .Map(_ => (DirectMessageOutcome)new DirectMessageOutcome.Refused()),
            CommandOutcome.Defect =>
                from _ in Log<RT>.Error(Category, Boundary<RT>.ExceptionOf(error),
                    "Could not DM the {Action} details in guild {GuildId} ({Outcome}): {Reason}", action, guild.Value,
                    CommandOutcome.Defect, error.Message)
                from __ in Alerts<RT>.Send(new Alert
                {
                    Severity = AlertSeverity.Warning,
                    Type = "ModerationDirectMessageFailure",
                    Discriminator = action,
                    Message = $"Could not DM the {action} details: {error.Message}",
                    Exception = Boundary<RT>.ExceptionOf(error).OrNull(),
                    GuildId = guild
                })
                select (DirectMessageOutcome)new DirectMessageOutcome.Failed(),
            var outcome =>
                Log<RT>.Warning(Category, Boundary<RT>.ExceptionOf(error),
                        "Could not DM the {Action} details in guild {GuildId} ({Outcome}): {Reason}", action,
                        guild.Value, outcome, error.Message)
                    .Map(_ => (DirectMessageOutcome)new DirectMessageOutcome.Failed())
        });
}

/// <summary>The telemetry every moderation action adds (spec 3.2, section 7). Both tags are bounded.</summary>
public static class ModerationTelemetry<RT> where RT : Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>Tags the command's root span and counts the action, with what happened to its DM.</summary>
    public static Eff<RT, Unit> Acted(string action, DirectMessageOutcome dm)
    {
        var tags = Tags.Of((TelemetryNames.ModerationAction, action), (TelemetryNames.ModerationDm, ModerationTags.Of(dm)));
        return Telemetry<RT>.Tag(tags).Bind(_ => Telemetry<RT>.Count(Counter.ModerationActions, tags));
    }

    /// <summary>An action that sends no DM, such as an unban: the <c>dm</c> tag is <c>none</c> (spec 3.3).</summary>
    public static Eff<RT, Unit> Acted(string action)
    {
        var tags = Tags.Of((TelemetryNames.ModerationAction, action), (TelemetryNames.ModerationDm, "none"));
        return Telemetry<RT>.Tag(tags).Bind(_ => Telemetry<RT>.Count(Counter.ModerationActions, tags));
    }
}

public static class ModerationTags
{
    /// <summary>The <c>grimoire.moderation.dm</c> value. Pure.</summary>
    [Pure]
    public static string Of(DirectMessageOutcome dm) => dm switch
    {
        DirectMessageOutcome.Sent => "sent",
        DirectMessageOutcome.NotInServer => "not_in_server",
        DirectMessageOutcome.Bot => "bot",
        DirectMessageOutcome.Refused => "refused",
        DirectMessageOutcome.Failed => "failed",
        // C# 15 can't prove this switch complete without closed (spec 4.1 Part B).
        _ => throw new UnreachableException($"Unhandled DM outcome {dm}.")
    };
}
