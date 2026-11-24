// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Sins;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation.Ban;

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

/// <summary>The ban and unban embeds (spec 3.3, section 3.6). Pure.</summary>
public static class BanEmbeds
{
    /// <summary>The reply. The event's log for the same ban is the same embed with the recorded sin.</summary>
    [Pure]
    public static DiscordEmbed Banned(BanRequest request, Option<SinId> sin, DirectMessageOutcome dm) =>
        ModerationEmbeds.Action("Banned", request.Target.Id, sin, request.Call.Acting.Actor,
                request.Reason, dm, GrimoireColor.Red, request.Call.At, ModerationEmbeds.NotRecordedYet)
            .Build();

    /// <summary>What the banned member is sent, before the ban, while the bot can still reach them.</summary>
    [Pure]
    public static DiscordEmbed DirectMessage(BanRequest request) =>
        ModerationEmbeds.DirectMessage("Banned",
            $"You have been banned from **{request.Call.GuildName}**{ModerationEmbeds.ForReason(request.Reason)}",
            GrimoireColor.Red);

    /// <summary>The ban's mod log post, from the event, however the ban was made.</summary>
    [Pure]
    public static DiscordEmbed Logged(UserId user, SinId sin, BanAttribution attribution, DateTimeOffset at) =>
        (attribution switch
        {
            BanAttribution.ByCommand(var pending) => ModerationEmbeds.Action("Banned", user, sin,
                new ModerationActor.Moderator(pending.Claim.Moderator), pending.Claim.Reason, pending.Claim.Dm,
                GrimoireColor.Red, pending.Claim.At),
            BanAttribution.FromAuditLog(var actor, var reason) => ModerationEmbeds.Action("Banned", user, sin, actor,
                reason, None, GrimoireColor.Red, at),
            BanAttribution.Unattributed(var reason) => ModerationEmbeds.Action("Banned", user, sin, None, reason,
                None, GrimoireColor.Red, at),
            // C# 15 can't prove this switch complete without closed (spec 4.1 Part B).
            _ => throw new UnreachableException($"Unhandled ban attribution {attribution}.")
        }).Build();

    /// <summary>The <c>/Unban</c> reply. The event posts the log, with the ban's sin.</summary>
    [Pure]
    public static DiscordEmbed Unbanned(UnbanRequest request) =>
        ModerationEmbeds.Action("Unbanned", request.Target.Id, None, request.Call.Acting.Actor,
                None, None, GrimoireColor.Green, request.Call.At)
            .Build();

    /// <summary>The unban's mod log post (KI-09): the ban's sin, who banned and who unbanned, each when known.</summary>
    [Pure]
    public static DiscordEmbed UnbanLogged(UserId user, LatestBan ban, Option<ModeratorId> unbannedBy,
        DateTimeOffset at)
    {
        var embed = new DiscordEmbedBuilder()
            .WithAuthor("Unbanned")
            .AddField("User", ModerationEmbeds.Mention(user), true)
            .AddField("Sin Id", $"**{ban.Sin}**", true);
        ModerationEmbeds.MentionOf(ban.BannedBy).IfSome(value => embed.AddField("Banned by", value, true));
        unbannedBy.IfSome(value => embed.AddField("Unbanned by", ModerationEmbeds.Mention(value), true));
        return embed.WithColor(GrimoireColor.Green).WithTimestamp(at).Build();
    }
}
