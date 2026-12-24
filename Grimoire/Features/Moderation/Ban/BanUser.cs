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
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;
using UsedImplicitlyAttribute = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Moderation.Ban;

/// <summary>
///     <c>/Ban</c>: the shell. It copies what the core needs and hands it to the runner. A ban deletes none of the
///     user's messages.
/// </summary>
[RequireGuild]
[ModuleGate(Module.Moderation)]
[RequireUserGuildPermissions(DiscordPermission.ManageMessages)]
[RequirePermissions([DiscordPermission.BanMembers], [])]
internal sealed class Ban(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Ban")]
    [Description("Bans a user from the server.")]
    public Task BanAsync(
        CommandContext ctx,
        [Parameter("user")] [Description("The user to ban.")] DiscordUser user,
        [MinMaxLength(maxLength: 1000)]
        [RemainingText]
        [Parameter("reason")]
        [Description(
            "The reason for the ban. This can be updated later with the 'Reason' command."
        )]
            string? reason = null
    ) =>
        runner.Run(
            ctx,
            (invocation, call) =>
                BanRequest.Validate(
                    invocation,
                    new BanInput(call, UserSnapshot.From(user), reason)
                ),
            BanUser<CommandRuntime>.Run
        );
}

/// <summary>The command's arguments, as the shell copied them from DSharpPlus. Unchecked.</summary>
public sealed record BanInput(ModeratorCallInput Call, UserSnapshot Target, string? Reason);

/// <summary>A ban that may go ahead. Only <see cref="Validate" /> makes one.</summary>
public sealed record BanRequest
{
    private BanRequest(ModeratorCall call, UserSnapshot target, Option<ModerationReason> reason)
    {
        this.Call = call;
        this.Target = target;
        this.Reason = reason;
    }

    /// <summary>The call's time is the sin's, through the claim, and the reply's.</summary>
    public ModeratorCall Call { get; }

    public UserSnapshot Target { get; }
    public Option<ModerationReason> Reason { get; }

    /// <summary>Pure and applicative: the call, not self, the optional reason.</summary>
    public static Validation<Error, BanRequest> Validate(Invocation invocation, BanInput input) =>
        (
            ModeratorCall.Of(invocation, input.Call),
            ModerationChecks.NotSelf(invocation, input.Target.Id, "ban"),
            ModerationChecks.OptionalReason(input.Reason)
        )
            .Apply((call, _, reason) => new BanRequest(call, input.Target, reason))
            .As();
}

/// <summary>
///     Everything <c>/Ban</c> does, in order: the member lookup, the rank check for a member, the DM, the claim, the
///     ban, then the wait for the event to record the sin. The event posts the mod log; the reply isn't logged. A
///     user who isn't in the server is still banned, with no rank check; a bot is looked up and rank-checked too.
/// </summary>
public static class BanUser<RT>
    where RT : Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, IAlertIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, IBanHandoffIO>
{
    public static Eff<RT, Reply> Run(BanRequest request) =>
        from member in Discord<RT>.FindMember(request.Call.Guild, request.Target.Id)
        from _ in Effect.ForSome(member, found => Ranked(request, found))
        from dm in ModerationDirectMessages<RT>.Send(
            Action,
            request.Call.Guild,
            request.Target,
            member,
            BanUser.DirectMessage(request)
        )
        from pending in BanHandoff<RT>.ExpectBan(
            request.Call.Guild,
            request.Target.Id,
            new BanClaim(request.Call.Acting.Moderator, request.Reason, request.Call.At, dm)
        )
        from __ in Banned(request, dm)
        from sin in BanHandoff<RT>.AwaitRecorded(pending, RecordTimeout)
        from ___ in Telemetry<RT>.Tag(
            Tags.Of((ModerationTelemetry.HandoffResult, sin.IsSome ? "recorded" : "timed_out"))
        )
        from ____ in ModerationTelemetry<RT>.Acted(Action, dm)
        select Reply.Of(BanEmbeds.Banned(request, sin, dm));

    /// <summary>How long the reply waits for the gateway event to record the sin.</summary>
    public static readonly TimeSpan RecordTimeout = TimeSpan.FromSeconds(5);

    private static Eff<RT, Unit> Ranked(BanRequest request, MemberSnapshot member) =>
        Settings<RT>
            .Read<ModerationConfig>(request.Call.Guild)
            .Bind(config =>
                ModerationRank
                    .Check(request.Call.Acting, member, Optional(config.MuteRole), Action)
                    .Match(Eff<RT, Unit>.Pure, Eff<RT, Unit>.Fail)
            );

    public const string Action = "ban";

    /// <summary>
    ///     The ban, cancelling the claim on any failure. A refusal says when the member was already sent the ban message.
    /// </summary>
    private static Eff<RT, Unit> Banned(BanRequest request, DirectMessageOutcome dm) =>
        Boundary<RT>
            .Attempt(
                Discord<RT>.Ban(
                    request.Call.Guild,
                    request.Target.Id,
                    request.Reason.Map(reason => reason.Value)
                )
            )
            .Bind(result =>
                result.Match(Eff<RT, Unit>.Pure, error =>
                    BanHandoff<RT>
                        .CancelBan(request.Call.Guild, request.Target.Id)
                        .Bind(_ =>
                            Eff<RT, Unit>.Fail(
                                ModerationErrors.AfterDirectMessage(error, dm, Action)
                            )
                        )
                )
            );
}

public static class BanUser
{
    /// <summary>What the banned member is sent, before the ban, while the bot can still reach them.</summary>
    [Pure]
    public static DiscordEmbed DirectMessage(BanRequest request) =>
        ModerationEmbeds.DirectMessage(
            "Banned",
            $"You have been banned from **{request.Call.GuildName}**{ModerationEmbeds.ForReason(request.Reason)}",
            GrimoireColor.Red
        );
}
