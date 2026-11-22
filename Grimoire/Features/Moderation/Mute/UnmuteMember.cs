// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation.Mute;

using Mute = Grimoire.Settings.Domain.Mute;

/// <summary>The command's arguments, as the shell copied them. Unchecked.</summary>
/// <param name="ModeratorName">The invoker's username, for the audit log, which shows a mention as a raw id.</param>
public sealed record UnmuteInput(UserSnapshot Target, string GuildName, string ModeratorName);

/// <summary>An unmute that may go ahead (spec 3.4, section 3.1). Only <see cref="Validate" /> makes one.</summary>
public sealed record UnmuteRequest
{
    private UnmuteRequest(GuildId guild, string guildName, ModeratorId moderator, string moderatorName,
        UserSnapshot target, DateTimeOffset at)
    {
        this.ModeratorName = moderatorName;
        this.Guild = guild;
        this.GuildName = guildName;
        this.Moderator = moderator;
        this.Target = target;
        this.At = at;
    }

    public GuildId Guild { get; }
    public string GuildName { get; }
    public ModeratorId Moderator { get; }
    public string ModeratorName { get; }
    public UserSnapshot Target { get; }
    public DateTimeOffset At { get; }

    /// <summary>Only the guild: unmuting is never harmful, so there's no rank or self check (today's rule).</summary>
    public static Validation<Error, UnmuteRequest> Validate(Invocation invocation, UnmuteInput input) =>
        ModerationChecks.InGuild(invocation)
            .Map(guild => new UnmuteRequest(guild, input.GuildName, new ModeratorId(invocation.User.Value),
                input.ModeratorName, input.Target, invocation.CreatedAt))
            .As();
}

/// <summary>What <c>/Unmute</c> has to do, from what it found (spec 3.4, section 3.5). Pure: <see cref="Of" />.</summary>
public abstract record UnmuteCase
{
    private UnmuteCase()
    {
    }

    /// <summary>No mute in force, and no mute role held.</summary>
    public sealed record NotMuted : UnmuteCase;

    /// <summary>A member holding the role: take it off, then end the mute if one is in force (MOD-115: none).</summary>
    public sealed record RoleToTakeOff(MemberSnapshot Member, RoleId Role, Option<Mute> Mute) : UnmuteCase;

    /// <summary>A mute in force with no role to take off: an absent member's, or one whose role is already off.</summary>
    public sealed record RecordOnly(Mute Mute) : UnmuteCase;

    /// <summary>A member's mute whose role no longer exists anywhere (MOD-118): clear it and explain.</summary>
    public sealed record NoRoleLeft(Mute Mute) : UnmuteCase;

    [Pure]
    public static UnmuteCase Of(Option<Mute> mute, Option<MemberSnapshot> member, Option<RoleId> role) =>
        (mute.Case, member.Case, role.Case) switch
        {
            (Mute inForce, MemberSnapshot present, RoleId found) when MuteRoles.Holds(present, found) =>
                new RoleToTakeOff(present, found, inForce),
            (Mute inForce, MemberSnapshot, null) => new NoRoleLeft(inForce),
            (Mute inForce, _, _) => new RecordOnly(inForce),
            (null, MemberSnapshot present, RoleId found) when MuteRoles.Holds(present, found) =>
                new RoleToTakeOff(present, found, None),
            _ => new NotMuted()
        };
}

/// <summary>
///     Everything <c>/Unmute</c> does (spec 3.4, section 2.2): find what there is, take the role off first, then end
///     the mute. If Discord refuses the role, the mute stays in force so the command can be run again (MOD-119).
/// </summary>
public static class UnmuteMember<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ILogIO>,
    Has<Eff<RT>, IAlertIO>, Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITimeIO>
{
    public const string Action = "unmute";

    public const string NoRoleLeftText =
        "The role this member was muted with no longer exists and no mute role is set, so I could not remove it. "
        + "Their mute is cleared; remove any mute role they still have by hand.";

    public static Eff<RT, Reply> Run(UnmuteRequest request) =>
        from config in Settings<RT>.Read<ModerationConfig>(request.Guild)
        from mute in Db<RT>.QueryOptional<MuteSql.MuteRecord>(MuteSql.InForce(request.Guild, request.Target.Id))
            .Map(row => row.Map(record => record.ToMute()))
        from member in Discord<RT>.FindMember(request.Guild, request.Target.Id)
        from role in MuteActions<RT>.ResolveRole(request.Guild, mute.Bind(found => Optional(found.MuteRoleId)),
            Optional(config.MuteRole))
        from reply in UnmuteCase.Of(mute, member, role) switch
        {
            UnmuteCase.NotMuted => Eff<RT, Reply>.Fail(
                new NotFound($"{ModerationEmbeds.Mention(request.Target.Id)} is not muted.")),
            UnmuteCase.RoleToTakeOff(var present, var found, var inForce) =>
                from _ in Discord<RT>.RevokeRole(request.Guild, request.Target.Id, found,
                    Some($"Unmuted by {request.ModeratorName}"))
                from __ in Effect.ForSome(inForce, _ => Ended(request))
                from done in Unmuted(request, Some(present), None)
                select done,
            UnmuteCase.RecordOnly => Ended(request).Bind(_ => Unmuted(request, member, None)),
            UnmuteCase.NoRoleLeft => Ended(request).Bind(_ => Unmuted(request, member, NoRoleLeftText)),
            var unhandled => throw new UnreachableException($"Unhandled unmute case {unhandled}.")
        }
        select reply;

    /// <summary>In force → Removed. No row updated means it ended meanwhile, which counts as done.</summary>
    private static Eff<RT, Unit> Ended(UnmuteRequest request) =>
        from _ in Db<RT>.Execute(MuteSql.Remove(request.Guild, request.Target.Id, request.Moderator, request.At))
        from __ in MuteTelemetry<RT>.Transition("removed", MuteTelemetry.ViaCommand)
        select unit;

    private static Eff<RT, Reply> Unmuted(UnmuteRequest request, Option<MemberSnapshot> member,
        Option<string> explanation) =>
        from dm in ModerationDirectMessages<RT>.Send(Action, request.Guild, request.Target, member,
            UnmuteEmbeds.DirectMessage(request))
        from _ in ModerationTelemetry<RT>.Acted(Action, dm)
        select Reply.Of(UnmuteEmbeds.Unmuted(request, dm, explanation))
            .Logged(request.Guild, GuildLogType.Moderation, request.At);
}

/// <summary>The unmute's embeds (spec 3.4, section 3.7). Pure.</summary>
public static class UnmuteEmbeds
{
    /// <summary>The reply and the log: green, or yellow with the explanation when no role was left (MOD-118).</summary>
    [Pure]
    public static DiscordEmbed Unmuted(UnmuteRequest request, DirectMessageOutcome dm, Option<string> explanation)
    {
        var embed = ModerationEmbeds.Action("Unmute", request.Target.Id, None,
            new ModerationActor.Moderator(request.Moderator), None, dm,
            explanation.IsSome ? GrimoireColor.Yellow : GrimoireColor.Green, request.At);
        explanation.IfSome(text => embed.WithDescription(text));
        return embed.Build();
    }

    [Pure]
    public static DiscordEmbed DirectMessage(UnmuteRequest request) =>
        ModerationEmbeds.DirectMessage("Unmuted",
            $"You have been unmuted in **{request.GuildName}** by {ModerationEmbeds.Mention(request.Moderator)}",
            GrimoireColor.Green);
}
