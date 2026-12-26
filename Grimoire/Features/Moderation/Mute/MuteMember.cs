// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ArgumentModifiers;
using DSharpPlus.Commands.ContextChecks;
using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using Grimoire.Features.Shared;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using JetBrains.Annotations;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation.Mute;

/// <summary>
///     <c>/Mute</c>: the shell. It copies what the core needs and hands it to the runner. It takes any user, not only a
///     member: someone who left is muted for when they return.
/// </summary>
[RequireGuild]
[ModuleGate(Module.Moderation)]
[RequireUserGuildPermissions(DiscordPermission.ManageMessages)]
[RequirePermissions([DiscordPermission.ManageRoles], [])]
internal sealed class MuteCommand(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Mute")]
    [Description("Mutes a user for a specified amount of time.")]
    public Task MuteAsync(
        CommandContext ctx,
        [Parameter("user")] [Description("The user to mute.")] DiscordUser user,
        [SlashAutoCompleteProvider<DurationAutoCompleteProvider>]
        [Parameter("duration")]
        [Description("How long the mute lasts, such as 10m, 2h or 7d (up to 36500 of a unit).")]
            DurationText duration,
        [MinMaxLength(maxLength: 1000)]
        [RemainingText]
        [Parameter("reason")]
        [Description("The reason for the mute.")]
            string? reason = null
    ) =>
        runner.Run(
            ctx,
            (invocation, call) =>
                MuteRequest.Validate(
                    invocation,
                    new MuteInput(call, UserSnapshot.From(user), duration.Value, reason)
                ),
            MuteMember<CommandRuntime>.Run
        );
}

/// <summary>The command's arguments, as the shell copied them. Unchecked.</summary>
/// <param name="Duration">The length as typed: "5m", "2 hours". Validation parses it.</param>
public sealed record MuteInput(
    ModeratorCallInput Call,
    UserSnapshot Target,
    string Duration,
    string? Reason
);

/// <summary>A mute that may go ahead. Only <see cref="Validate" /> makes one.</summary>
public sealed record MuteRequest
{
    private MuteRequest(
        ModeratorCall call,
        UserSnapshot target,
        ModerationDuration duration,
        Option<ModerationReason> reason
    )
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

    /// <summary>Pure and applicative: the call, not self, the duration, the reason.</summary>
    public static Validation<Error, MuteRequest> Validate(Invocation invocation, MuteInput input) =>
        (
            ModeratorCall.Of(invocation, input.Call),
            ModerationChecks.NotSelf(invocation, input.Target.Id, "mute"),
            ModerationDuration.Parse(input.Duration),
            ModerationChecks.OptionalReason(input.Reason)
        )
            .Apply(
                (call, _, duration, reason) => new MuteRequest(call, input.Target, duration, reason)
            )
            .As();
}

/// <summary>
///     Everything <c>/Mute</c> does, in order: the setup checks that can refuse before anything is recorded, the record
///     (the sin and a Pending mute, in one transaction), the first try at giving the role, the DM, then the reply. The
///     processor retries anything this try couldn't do.
/// </summary>
public static class MuteMember<RT>
    where RT : Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, IAlertIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(MuteRequest request) =>
        from config in Settings<RT>.Read<ModerationConfig>(request.Call.Guild)
        from muteRole in Effect.Require<RT, RoleId>(
            Optional(config.MuteRole),
            new NotFound(NotConfigured)
        )
        from member in Discord<RT>.FindMember(request.Call.Guild, request.Target.Id)
        from _ in Effect.ForSome(member, target =>
            ModerationRank
                .Check(request.Call.Acting, target, Some(muteRole), Action)
                .Match(Eff<RT, Unit>.Pure, Eff<RT, Unit>.Fail)
        )
        from role in Effect.OrNone(Discord<RT>.GetRole(request.Call.Guild, muteRole))
        from found in Effect.Require<RT, RoleSnapshot>(role, new NotFound(RoleDeleted))
        from __ in Effect.Unless(
            BotRank.CanGive(request.Call.Acting, found),
            Eff<RT, Unit>.Fail(RoleAboveTheBot(request.Call.Guild))
        )
        from mute in MuteActions<RT>.Record(
            NewSin.Mute(
                request.Call.Acting.Actor,
                request.Target.Id,
                request.Call.Guild,
                request.Call.At,
                request.Reason
            ),
            new MuteOrder(
                request.Call.Guild,
                request.Target.Id,
                request.Call.Acting.Actor,
                request.Call.At,
                request.Duration,
                muteRole
            ),
            request.Call.Acting.Moderator
        )
        from application in member.Match(
            target =>
                MuteActions<RT>.Give(
                    mute,
                    target,
                    muteRole,
                    request.Reason.Map(reason => reason.Value).IfNone(string.Empty)
                ),
            () => Eff<RT, MuteApplication>.Pure(new MuteApplication.AwaitingRejoin())
        )
        from dm in ModerationDirectMessages<RT>.Send(
            Action,
            request.Call.Guild,
            request.Target,
            member,
            MuteEmbeds.DirectMessage(request)
        )
        from ___ in ModerationTelemetry<RT>.Acted(Action, dm)
        from ____ in MuteTelemetry<RT>.Applied(application, MuteTelemetry.ViaCommand)
        select Reply
            .Of(MuteEmbeds.Muted(request, mute.Sin, dm, application))
            .Logged(request.Call.Guild, GuildLogType.Moderation, request.Call.At);

    public const string NotConfigured =
        "The mute role is not configured. Please configure it before using this command.";

    public const string Action = "mute";

    public const string RoleDeleted =
        "The configured mute role does not exist. Please configure it again before using this command.";

    /// <summary>
    ///     The mute role at or above the bot's highest role: nothing is recorded.
    ///     The refusal renders the missing-permission help and raises the guild issue.
    /// </summary>
    public static Forbidden RoleAboveTheBot(GuildId guild) =>
        new(
            "I can't give the mute role: it's at or above my highest role. I need **Manage Roles**, and my role "
                + "above the mute role.",
            new BotRefusal(guild, None, "Manage Roles", "give the mute role", true)
        );
}
