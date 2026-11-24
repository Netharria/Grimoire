// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation.Mute;

using Mute = Grimoire.Settings.Domain.Mute;

/// <summary>The command's arguments, as the shell copied them. Unchecked.</summary>
/// <param name="Duration">The length as typed: "5m", "2 hours" (owner, 2026-11-21). Validation parses it.</param>
public sealed record MuteInput(ModeratorCallInput Call, UserSnapshot Target, string Duration, string? Reason);

/// <summary>A mute that may go ahead (spec 3.4, section 3.1). Only <see cref="Validate" /> makes one.</summary>
public sealed record MuteRequest
{
    private MuteRequest(ModeratorCall call, UserSnapshot target, ModerationDuration duration,
        Option<ModerationReason> reason)
    {
        this.Call = call;
        this.Target = target;
        this.Duration = duration;
        this.Reason = reason;
    }

    /// <summary>The call's time is the sin's, the mute's and the reply's.</summary>
    public ModeratorCall Call { get; }

    public UserSnapshot Target { get; }
    public ModerationDuration Duration { get; }
    public Option<ModerationReason> Reason { get; }

    /// <summary>Pure and applicative (Q2a): the call, not self (Q32), the duration (Q31), the reason (Q30).</summary>
    public static Validation<Error, MuteRequest> Validate(Invocation invocation, MuteInput input) =>
        (ModeratorCall.Of(invocation, input.Call),
            ModerationChecks.NotSelf(invocation, input.Target.Id, "mute"),
            ModerationDuration.Parse(input.Duration),
            ModerationChecks.OptionalReason(input.Reason))
        .Apply((call, _, duration, reason) => new MuteRequest(call, input.Target, duration, reason))
        .As();
}

/// <summary>
///     Everything <c>/Mute</c> does, in order (spec 3.4, section 2.1): the setup checks that can refuse before anything
///     is recorded, the record (the sin and a Pending mute, in one transaction), the first try at giving the role, the
///     DM, then the reply. The processor retries anything this try couldn't do.
/// </summary>
public static class MuteMember<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ILogIO>,
    Has<Eff<RT>, IAlertIO>, Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITimeIO>
{
    public const string Action = "mute";

    public const string NotConfigured =
        "The mute role is not configured. Please configure it before using this command.";

    public const string RoleDeleted =
        "The configured mute role does not exist. Please configure it again before using this command.";

    public static Eff<RT, Reply> Run(MuteRequest request) =>
        from config in Settings<RT>.Read<ModerationConfig>(request.Call.Guild)
        from muteRole in Effect.Require<RT, RoleId>(Optional(config.MuteRole), new NotFound(NotConfigured))
        from member in Discord<RT>.FindMember(request.Call.Guild, request.Target.Id)
        from _ in Effect.ForSome(member, target =>
            ModerationRank.Check(request.Call.Acting, target, Some(muteRole), Action)
                .Match(Succ: Eff<RT, Unit>.Pure, Fail: Eff<RT, Unit>.Fail))
        from role in Effect.OrNone(Discord<RT>.GetRole(request.Call.Guild, muteRole))
        from found in Effect.Require<RT, RoleSnapshot>(role, new NotFound(RoleDeleted))
        from __ in BotRank.CanGive(request.Call.Acting, found)
            ? Effect.Done<RT>()
            : Eff<RT, Unit>.Fail(RoleAboveTheBot(request.Call.Guild))
        from mute in MuteActions<RT>.Record(
            NewSin.Mute(request.Call.Acting.Actor, request.Target.Id, request.Call.Guild, request.Call.At,
                request.Reason),
            new MuteOrder(request.Call.Guild, request.Target.Id, request.Call.Acting.Moderator, request.Call.At,
                request.Duration, muteRole))
        from application in member.Match(
            Some: target => MuteActions<RT>.Give(mute, target, muteRole,
                request.Reason.Map(reason => reason.Value).IfNone(string.Empty)),
            None: () => Eff<RT, MuteApplication>.Pure(new MuteApplication.AwaitingRejoin()))
        from dm in ModerationDirectMessages<RT>.Send(Action, request.Call.Guild, request.Target, member,
            MuteEmbeds.DirectMessage(request))
        from ___ in ModerationTelemetry<RT>.Acted(Action, dm)
        from ____ in MuteTelemetry<RT>.Applied(application, MuteTelemetry.ViaCommand)
        select Reply.Of(MuteEmbeds.Muted(request, mute.SinId, dm, application))
            .Logged(request.Call.Guild, GuildLogType.Moderation, request.Call.At);

    /// <summary>
    ///     The mute role at or above the bot's highest role (MOD-107): Discord would refuse every grant, so nothing is
    ///     recorded. The refusal renders the missing-permission help and raises the guild issue (spec 1.4).
    /// </summary>
    public static Forbidden RoleAboveTheBot(GuildId guild) =>
        new("I can't give the mute role: it's at or above my highest role. I need **Manage Roles**, and my role "
            + "above the mute role.",
            new BotRefusal(guild, None, "Manage Roles", "give the mute role", AboutRoleOrder: true));
}

/// <summary>The telemetry the mute effects add (spec 3.4, section 7). Every tag is bounded.</summary>
public static class MuteTelemetry
{
    public const string ViaCommand = "command";
    public const string ViaProcessor = "processor";
    public const string ViaRejoin = "rejoin";
    public const string ViaStartup = "startup";

    [Pure]
    public static string Of(MuteApplication application) => application switch
    {
        MuteApplication.Applied => "applied",
        MuteApplication.AwaitingRejoin => "awaiting_rejoin",
        MuteApplication.Queued => "queued",
        _ => throw new UnreachableException($"Unhandled mute application {application}.")
    };
}

public static class MuteTelemetry<RT> where RT : Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>Tags the root span with how the role went, and counts an activation.</summary>
    public static Eff<RT, Unit> Applied(MuteApplication application, string via) =>
        from _ in Telemetry<RT>.Tag(Tags.Of((TelemetryNames.MuteApplication, MuteTelemetry.Of(application))))
        from __ in application is MuteApplication.Applied { Activated: true }
            ? Transition("activated", via)
            : Effect.Done<RT>()
        select unit;

    /// <summary>A mute changing state: <c>activated</c>, <c>expired</c>, <c>gave_up</c> or <c>removed</c>.</summary>
    public static Eff<RT, Unit> Transition(string transition, string via) =>
        Telemetry<RT>.Count(Counter.MuteTransitions,
            Tags.Of((TelemetryNames.MuteTransition, transition), (TelemetryNames.MuteVia, via)));

    /// <summary>A role given back to someone who left during their mute.</summary>
    public static Eff<RT, Unit> Restored(string via) =>
        Telemetry<RT>.Count(Counter.MutesRestored, Tags.Of((TelemetryNames.MuteVia, via)));
}

/// <summary>The mute's embeds (spec 3.4, section 3.7). Pure.</summary>
public static class MuteEmbeds
{
    /// <summary>
    ///     The reply, and the mod log post: User, Sin Id and Moderator on the first row, Length and Notified on the
    ///     second (owner, 2026-11-21), then the Reason, and a Status only when the role isn't on yet (UX 2).
    /// </summary>
    [Pure]
    public static DiscordEmbed Muted(MuteRequest request, SinId sin, DirectMessageOutcome dm,
        MuteApplication application)
    {
        var embed = ModerationEmbeds.Action("Mute", request.Target.Id, sin,
                request.Call.Acting.Actor, None, None, GrimoireColor.Red, request.Call.At)
            .AddField("Length", request.Duration.ToString(), true)
            .AddField("Notified", ModerationEmbeds.Notified(dm), true);
        request.Reason.IfSome(reason => embed.AddField("Reason", reason.Value));
        MuteRoles.Status(application).IfSome(status => embed.AddField("Status", status));
        return embed.Build();
    }

    /// <summary>What the muted member is sent (UX 4: the server in bold).</summary>
    [Pure]
    public static DiscordEmbed DirectMessage(MuteRequest request) =>
        ModerationEmbeds.DirectMessage("Muted",
            $"You have been muted in **{request.Call.GuildName}** for {request.Duration} by "
            + $"{ModerationEmbeds.Mention(request.Call.Acting.Moderator)}{ModerationEmbeds.ForReason(request.Reason)}",
            GrimoireColor.Red);

    /// <summary>What the member is sent when the mute ends (UX 4).</summary>
    [Pure]
    public static DiscordEmbed Ended(string guildName) =>
        ModerationEmbeds.DirectMessage("Mute ended", $"Your mute in **{guildName}** has ended.", GrimoireColor.Green);

    /// <summary>The mod log's line for an expiry (today's text).</summary>
    [Pure]
    public static string ExpiredLog(UserId user) => $"Mute on {ModerationEmbeds.Mention(user)} has expired.";

    /// <summary>A queued or waiting mute that's now in force (UX 5).</summary>
    [Pure]
    public static string NowInForceLog(UserId user) => $"Mute on {ModerationEmbeds.Mention(user)} is now in force.";

    /// <summary>A Pending mute that ran out before it could be applied (UX 5).</summary>
    [Pure]
    public static string EndedUnappliedLog(UserId user) =>
        $"Mute on {ModerationEmbeds.Mention(user)} ended before it could be applied.";

    /// <summary>An expiry that gave up (TD-4): the role may still be on the member.</summary>
    [Pure]
    public static string GaveUpLog(UserId user, ItemFailure failure) =>
        $"Mute on {ModerationEmbeds.Mention(user)} ended, but I couldn't take the mute role off: "
        + $"{GaveUpWhy(failure)}. Remove it by hand.";

    /// <summary>A member who rejoined during their mute (UX 5).</summary>
    [Pure]
    public static string RejoinedLog(UserId user) =>
        $"{ModerationEmbeds.Mention(user)} rejoined while muted; the mute role is back on.";

    /// <summary>The startup check's restore (spec 3.4, section 2.5).</summary>
    [Pure]
    public static string RestoredLog(UserId user) =>
        $"{ModerationEmbeds.Mention(user)} rejoined while I was offline; the mute role is back on.";

    [Pure]
    private static string GaveUpWhy(ItemFailure failure) => failure switch
    {
        ItemFailure.Refused => "I'm not allowed to (Manage Roles, or the role order)",
        ItemFailure.Defect => "something went wrong",
        ItemFailure.TargetGone => "they weren't in the server",
        ItemFailure.RoleGone => "the mute role no longer exists",
        _ => throw new UnreachableException($"Unhandled failure {failure}.")
    };
}
