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
using Grimoire.Settings.Services;
using JetBrains.Annotations;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Moderation.Kick;

/// <summary><c>/Kick</c>: the shell (spec 3.3). It copies what the core needs and hands it to the runner.</summary>
[RequireGuild]
[ModuleGate(Module.Moderation)]
[RequireUserGuildPermissions(DiscordPermission.KickMembers)]
[RequirePermissions([DiscordPermission.KickMembers], [])]
internal sealed class Kick(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Kick")]
    [Description("Kick a member from the server.")]
    public Task KickAsync(CommandContext ctx,
        [Parameter("member")] [Description("The member to kick.")]
        DiscordMember member,
        [MinMaxLength(maxLength: 1000)] [RemainingText] [Parameter("reason")] [Description("The reason for the kick.")]
        string? reason = null)
        => runner.Run(ctx,
            invocation => KickRequest.Validate(invocation,
                new KickInput(ModeratorCallInput.From(ctx), MemberSnapshot.From(member), reason)),
            KickMember<CommandRuntime>.Run);
}

/// <summary>The command's arguments, as the shell copied them. Unchecked.</summary>
public sealed record KickInput(ModeratorCallInput Call, MemberSnapshot Target, string? Reason);

/// <summary>A kick that may go ahead (spec 3.3, section 3.1). Only <see cref="Validate" /> makes one.</summary>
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

    /// <summary>Pure and applicative (Q2a): the call, not self (Q32), the optional reason (Q30).</summary>
    public static Validation<Error, KickRequest> Validate(Invocation invocation, KickInput input) =>
        (ModeratorCall.Of(invocation, input.Call),
            ModerationChecks.NotSelf(invocation, input.Target.User.Id, "kick"),
            ModerationChecks.OptionalReason(input.Reason))
        .Apply((call, _, reason) => new KickRequest(call, input.Target, reason))
        .As();
}

/// <summary>
///     Everything <c>/Kick</c> does, in order (spec 3.3, section 2.3): the rank check, the DM while the bot can still
///     reach them, the kick, then the sin. The kick comes before the sin, so a refused kick records nothing.
/// </summary>
public static class KickMember<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ILogIO>,
    Has<Eff<RT>, IAlertIO>, Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITimeIO>
{
    public const string Action = "kick";

    public static Eff<RT, Reply> Run(KickRequest request) =>
        from config in Settings<RT>.Read<ModerationConfig>(request.Call.Guild)
        from _ in ModerationRank.Check(request.Call.Acting, request.Target, Optional(config.MuteRole), Action)
            .Match(Succ: Eff<RT, LanguageExt.Unit>.Pure, Fail: Eff<RT, LanguageExt.Unit>.Fail)
        from dm in ModerationDirectMessages<RT>.Send(Action, request.Call.Guild, request.Target.User,
            Some(request.Target), KickEmbeds.DirectMessage(request))
        from __ in Discord<RT>.Kick(request.Call.Guild, request.Target.User.Id,
            request.Reason.Map(reason => reason.Value))
        from sin in Db<RT>.WriteReturning<SinId>(SinSql.Insert(NewSin.Kick(
            request.Call.Acting.Actor, request.Target.User.Id, request.Call.Guild, request.Call.At,
            request.Reason)))
        from ___ in ModerationTelemetry<RT>.Acted(Action, dm)
        select Reply.Of(KickEmbeds.Kicked(request, sin, dm))
            .Logged(request.Call.Guild, GuildLogType.Moderation, request.Call.At);
}
