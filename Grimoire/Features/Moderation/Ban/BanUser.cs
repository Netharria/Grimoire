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
using Grimoire.Settings.Services;
using JetBrains.Annotations;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation.Ban;

/// <summary>
///     <c>/Ban</c>: the shell (spec 3.3). It copies what the core needs and hands it to the runner. The message-deletion
///     options went (owner, 2026-11-20): a ban deletes none of the user's messages, which was the default.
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
    public Task BanAsync(CommandContext ctx,
        [Parameter("user")] [Description("The user to ban.")]
        DiscordUser user,
        [MinMaxLength(maxLength: 1000)]
        [RemainingText]
        [Parameter("reason")]
        [Description("The reason for the ban. This can be updated later with the 'Reason' command.")]
        string? reason = null)
        => runner.Run(ctx,
            invocation => BanRequest.Validate(invocation,
                new BanInput(ModeratorCallInput.From(ctx), UserSnapshot.From(user), reason)),
            BanUser<CommandRuntime>.Run);
}

/// <summary>The command's arguments, as the shell copied them from DSharpPlus. Unchecked.</summary>
public sealed record BanInput(ModeratorCallInput Call, UserSnapshot Target, string? Reason);

/// <summary>A ban that may go ahead (spec 3.3, section 3.1). Only <see cref="Validate" /> makes one.</summary>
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

    /// <summary>Pure and applicative (Q2a): the call, not self (Q32), the optional reason (Q30).</summary>
    public static Validation<Error, BanRequest> Validate(Invocation invocation, BanInput input) =>
        (ModeratorCall.Of(invocation, input.Call),
            ModerationChecks.NotSelf(invocation, input.Target.Id, "ban"),
            ModerationChecks.OptionalReason(input.Reason))
        .Apply((call, _, reason) => new BanRequest(call, input.Target, reason))
        .As();
}

/// <summary>
///     Everything <c>/Ban</c> does, in order (spec 3.3, section 2.1): the member lookup, the rank check for a member, the
///     DM, the claim, the ban, then the wait for the event to record the sin. The event posts the mod log, so the reply
///     isn't logged.
/// </summary>
public static class BanUser<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ILogIO>, Has<Eff<RT>, IAlertIO>,
    Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITimeIO>, Has<Eff<RT>, IBanHandoffIO>
{
    public const string Action = "ban";

    /// <summary>How long the reply waits for the gateway event to record the sin (KI-03).</summary>
    public static readonly TimeSpan RecordTimeout = TimeSpan.FromSeconds(5);

    public static Eff<RT, Reply> Run(BanRequest request) =>
        // None for a user who isn't in the server: Discord can still ban them, and nobody's rank protects them. Bots
        // are looked up too, since a bot the bot can't outrank is refused (MOD-20).
        from member in Discord<RT>.FindMember(request.Call.Guild, request.Target.Id)
        from _ in Effect.ForSome(member, found => Ranked(request, found))
        from dm in ModerationDirectMessages<RT>.Send(Action, request.Call.Guild, request.Target, member,
            BanEmbeds.DirectMessage(request))
        from pending in BanHandoff<RT>.ExpectBan(request.Call.Guild, request.Target.Id,
            new BanClaim(request.Call.Acting.Moderator, request.Reason, request.Call.At, dm))
        from __ in Banned(request)
        from sin in BanHandoff<RT>.AwaitRecorded(pending, RecordTimeout)
        from ___ in Telemetry<RT>.Tag(Tags.Of((TelemetryNames.HandoffResult, sin.IsSome ? "recorded" : "timed_out")))
        from ____ in ModerationTelemetry<RT>.Acted(Action, dm)
        select Reply.Of(BanEmbeds.Banned(request, sin, dm));

    private static Eff<RT, Unit> Ranked(BanRequest request, MemberSnapshot member) =>
        Settings<RT>.Read<ModerationConfig>(request.Call.Guild).Bind(config =>
            ModerationRank.Check(request.Call.Acting, member, Optional(config.MuteRole), Action)
                .Match(Succ: Eff<RT, Unit>.Pure, Fail: Eff<RT, Unit>.Fail));

    /// <summary>The ban, cancelling the claim on any failure, so it can't be pinned on a later outside ban (MOD-11).</summary>
    private static Eff<RT, Unit> Banned(BanRequest request) =>
        Boundary<RT>.Attempt(Discord<RT>.Ban(request.Call.Guild, request.Target.Id,
                request.Reason.Map(reason => reason.Value)))
            .Bind(result => result.Match(
                Succ: Eff<RT, Unit>.Pure,
                Fail: error => BanHandoff<RT>.CancelBan(request.Call.Guild, request.Target.Id)
                    .Bind(_ => Eff<RT, Unit>.Fail(error))));
}
