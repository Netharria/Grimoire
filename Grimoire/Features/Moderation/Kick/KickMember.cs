// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ArgumentModifiers;
using DSharpPlus.Commands.ContextChecks;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Moderation.Kick;

/// <summary><c>/Kick</c>: the shell. It copies what the core needs and hands it to the runner.</summary>
[RequireGuild]
[ModuleGate(Module.Moderation)]
[RequireUserGuildPermissions(DiscordPermission.ManageMessages)]
[RequirePermissions([DiscordPermission.KickMembers], [])]
internal sealed class Kick(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Kick")]
    [Description("Kick a member from the server.")]
    public Task KickAsync(
        CommandContext ctx,
        [Parameter("member")] [Description("The member to kick.")] DiscordMember member,
        [MinMaxLength(maxLength: 1000)]
        [RemainingText]
        [Parameter("reason")]
        [Description("The reason for the kick.")]
            string? reason = null
    ) =>
        runner.Run(
            ctx,
            (invocation, call) =>
                KickRequest.Validate(
                    invocation,
                    new KickInput(call, MemberSnapshot.From(member), reason)
                ),
            KickMember<CommandRuntime>.Run
        );
}

/// <summary>The command's arguments, as the shell copied them. Unchecked.</summary>
public sealed record KickInput(ModeratorCallInput Call, MemberSnapshot Target, string? Reason);

/// <summary>A kick that may go ahead. Only <see cref="Validate" /> makes one.</summary>
public sealed record KickRequest
{
    private KickRequest(ModeratorCall call, MemberSnapshot target, Option<ModerationReason> reason)
    {
        this.Call = call;
        this.Target = target;
        this.Reason = reason;
    }

    public ModeratorCall Call { get; }
    public MemberSnapshot Target { get; }
    public Option<ModerationReason> Reason { get; }

    /// <summary>Pure and applicative: the call, not self, the optional reason.</summary>
    public static Validation<Error, KickRequest> Validate(Invocation invocation, KickInput input) =>
        (
            ModeratorCall.Of(invocation, input.Call),
            ModerationChecks.NotSelf(invocation, input.Target.User.Id, "kick"),
            ModerationChecks.OptionalReason(input.Reason)
        )
            .Apply((call, _, reason) => new KickRequest(call, input.Target, reason))
            .As();
}

/// <summary>
///     Everything <c>/Kick</c> does, in order: the rank check, the DM while the bot can still reach them, the kick,
///     then the sin. The kick comes before the sin, so a refused kick records nothing.
/// </summary>
public static class KickMember<RT>
    where RT : Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, IAlertIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(KickRequest request) =>
        from config in Settings<RT>.Read<ModerationConfig>(request.Call.Guild)
        from _ in ModerationRank
            .Check(request.Call.Acting, request.Target, Optional(config.MuteRole), Action)
            .Match(Eff<RT, Unit>.Pure, Eff<RT, Unit>.Fail)
        from dm in ModerationDirectMessages<RT>.Send(
            Action,
            request.Call.Guild,
            request.Target.User,
            Some(request.Target),
            KickMember.DirectMessage(request)
        )
        from __ in Discord<RT>
            .Kick(
                request.Call.Guild,
                request.Target.User.Id,
                request.Reason.Map(reason => reason.Value)
            )
            .MapFail(error => ModerationErrors.AfterDirectMessage(error, dm, Action))
        from sin in Db<RT>.WriteReturning<SinId>(
            SinSql.Insert(
                NewSin.Kick(
                    request.Call.Acting.Actor,
                    request.Target.User.Id,
                    request.Call.Guild,
                    request.Call.At,
                    request.Reason
                )
            )
        )
        from ___ in ModerationTelemetry<RT>.Acted(Action, dm)
        select Reply
            .Of(KickMember.Kicked(request, sin, dm))
            .Logged(request.Call.Guild, GuildLogType.Moderation, request.Call.At);

    public const string Action = "kick";
}

public static class KickMember
{
    /// <summary>What the kicked member is sent, before the kick.</summary>
    [Pure]
    public static DiscordEmbed DirectMessage(KickRequest request) =>
        ModerationEmbeds.DirectMessage(
            "Kicked",
            $"You have been kicked from **{request.Call.GuildName}**{ModerationEmbeds.ForReason(request.Reason)}",
            GrimoireColor.Yellow
        );

    /// <summary>The reply, and the mod log post.</summary>
    [Pure]
    public static DiscordEmbed Kicked(KickRequest request, SinId sin, DirectMessageOutcome dm) =>
        ModerationEmbeds
            .Action(
                "Kick",
                request.Target.User.Id,
                sin,
                request.Call.Acting.Actor,
                request.Reason,
                dm,
                GrimoireColor.Yellow,
                request.Call.At
            )
            .Build();
}
