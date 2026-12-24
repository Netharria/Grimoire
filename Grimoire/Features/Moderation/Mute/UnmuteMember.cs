// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ContextChecks;
using Grimoire.Features.Shared;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;
using UsedImplicitly = JetBrains.Annotations.UsedImplicitlyAttribute;

namespace Grimoire.Features.Moderation.Mute;

#pragma warning disable IDE0065
using Mute = Domain.Mute;
#pragma warning restore IDE0065

/// <summary><c>/Unmute</c>: the shell. It takes any user, and cancels a waiting mute too.</summary>
[RequireGuild]
[ModuleGate(Module.Moderation)]
[RequireUserGuildPermissions(DiscordPermission.ManageMessages)]
[RequirePermissions([DiscordPermission.ManageRoles], [])]
internal sealed class UnmuteCommand(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Unmute")]
    [Description("Unmutes a user.")]
    public Task UnmuteAsync(
        CommandContext ctx,
        [Parameter("user")] [Description("The user to unmute.")] DiscordUser user
    ) =>
        runner.Run(
            ctx,
            (invocation, call) =>
                UnmuteRequest.Validate(invocation, new UnmuteInput(call, UserSnapshot.From(user))),
            UnmuteMember<CommandRuntime>.Run
        );
}

/// <summary>The command's arguments, as the shell copied them. Unchecked.</summary>
public sealed record UnmuteInput(ModeratorCallInput Call, UserSnapshot Target);

/// <summary>An unmute that may go ahead. Only <see cref="Validate" /> makes one.</summary>
public sealed record UnmuteRequest
{
    private UnmuteRequest(ModeratorCall call, UserSnapshot target)
    {
        this.Call = call;
        this.Target = target;
    }

    /// <summary>The audit log's moderator name is the call's: <see cref="ActingMembers.ModeratorName" />.</summary>
    public ModeratorCall Call { get; }

    public UserSnapshot Target { get; }

    /// <summary>Only the call: there's no rank or self check.</summary>
    public static Validation<Error, UnmuteRequest> Validate(
        Invocation invocation,
        UnmuteInput input
    ) =>
        ModeratorCall
            .Of(invocation, input.Call)
            .Map(call => new UnmuteRequest(call, input.Target))
            .As();
}

/// <summary>
///     Everything <c>/Unmute</c> does: find what there is, take the role off first, then end the mute. If Discord
///     refuses the role, the mute stays in force so the command can be run again.
/// </summary>
public static class UnmuteMember<RT>
    where RT : Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, IAlertIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(UnmuteRequest request) =>
        from config in Settings<RT>.Read<ModerationConfig>(request.Call.Guild)
        from mute in Db<RT>
            .QueryOptional<MuteSql.MuteRecord>(
                MuteSql.InForce(request.Call.Guild, request.Target.Id)
            )
            .Map(row => row.Map(record => record.ToMute()))
        from member in Discord<RT>.FindMember(request.Call.Guild, request.Target.Id)
        from recorded in RecordedRole(request, mute, member)
        from role in MuteActions<RT>.ResolveRole(
            request.Call.Guild,
            recorded,
            Optional(config.MuteRole)
        )
        from reply in UnmuteFor(request, UnmuteCase.Of(mute, member, role), member)
        select reply;

    /// <summary>
    ///     The role the mute was given with: the mute in force's; with none in force, the role of the member's latest
    ///     mute that ended while the bot was out of the server, when the member still holds it.
    /// </summary>
    private static Eff<RT, Option<RoleId>> RecordedRole(
        UnmuteRequest request,
        Option<Mute> inForce,
        Option<MemberSnapshot> member
    ) =>
        inForce.IsSome || member.IsNone
            ? Eff<RT, Option<RoleId>>.Pure(inForce.Bind(found => found.MuteRole))
            : Db<RT>
                .QueryOptional<MuteSql.MuteRecord>(
                    MuteSql.LatestUnlifted(request.Call.Guild, request.Target.Id)
                )
                .Map(latest =>
                    UnmuteCase.HeldStrandedRole(latest.Map(record => record.ToMute()), member)
                );

    /// <summary>The role first, then the record: a refused role leaves the mute in force.</summary>
    private static Eff<RT, Reply> UnmuteFor(
        UnmuteRequest request,
        UnmuteCase what,
        Option<MemberSnapshot> member
    ) =>
        what switch
        {
            UnmuteCase.NotMuted => Eff<RT, Reply>.Fail(
                new NotFound($"{MentionText.Of(request.Target.Id)} is not muted.")
            ),
            UnmuteCase.RoleToTakeOff(var present, var found, var inForce) =>
                from _ in Discord<RT>.RevokeRole(
                    request.Call.Guild,
                    request.Target.Id,
                    found,
                    Some($"Unmuted by {request.Call.Acting.ModeratorName}")
                )
                from __ in Effect.ForSome(inForce, _ => Ended(request))
                from done in Unmuted(request, Some(present), None)
                select done,
            UnmuteCase.RecordOnly => Ended(request).Bind(_ => Unmuted(request, member, None)),
            UnmuteCase.NoRoleLeft => Ended(request)
                .Bind(_ => Unmuted(request, member, NoRoleLeftText)),
        };

    private static Eff<RT, Reply> Unmuted(
        UnmuteRequest request,
        Option<MemberSnapshot> member,
        Option<string> explanation
    ) =>
        from dm in ModerationDirectMessages<RT>.Send(
            Action,
            request.Call.Guild,
            request.Target,
            member,
            UnmuteEmbeds.DirectMessage(request)
        )
        from _ in ModerationTelemetry<RT>.Acted(Action, dm)
        select Reply
            .Of(UnmuteEmbeds.Unmuted(request, dm, explanation))
            .Logged(request.Call.Guild, GuildLogType.Moderation, request.Call.At);

    public const string Action = "unmute";

    /// <summary>In force → Removed. No row updated means it ended meanwhile, which counts as done.</summary>
    private static Eff<RT, Unit> Ended(UnmuteRequest request) =>
        from _ in Db<RT>.Execute(
            MuteSql.Remove(
                request.Call.Guild,
                request.Target.Id,
                request.Call.Acting.Moderator,
                request.Call.At
            )
        )
        from __ in MuteTelemetry<RT>.Transition("removed", MuteTelemetry.ViaCommand)
        select unit;

    public const string NoRoleLeftText =
        "The role this member was muted with no longer exists and no mute role is set, so I could not remove it. "
        + "Their mute is cleared; remove any mute role they still have by hand.";
}

/// <summary>What <c>/Unmute</c> has to do, from what it found. Pure: <see cref="Of" />.</summary>
public closed record UnmuteCase
{
    /// <summary>The stranded mute's role, when the member still holds it.</summary>
    [Pure]
    public static Option<RoleId> HeldStrandedRole(
        Option<Mute> stranded,
        Option<MemberSnapshot> member
    ) =>
        stranded
            .Bind(found => found.MuteRole)
            .Filter(role => member.Exists(present => MuteRoles.Holds(present, role)));

    [Pure]
    public static UnmuteCase Of(
        Option<Mute> mute,
        Option<MemberSnapshot> member,
        Option<RoleId> role
    ) =>
        (mute.Case, member.Case, role.Case) switch
        {
            (Mute inForce, MemberSnapshot present, RoleId found)
                when MuteRoles.Holds(present, found) => new RoleToTakeOff(present, found, inForce),
            (Mute inForce, MemberSnapshot, null) => new NoRoleLeft(inForce),
            (Mute inForce, _, _) => new RecordOnly(inForce),
            (null, MemberSnapshot present, RoleId found) when MuteRoles.Holds(present, found) =>
                new RoleToTakeOff(present, found, None),
            _ => new NotMuted(),
        };

    /// <summary>No mute in force, and no mute role held.</summary>
    public sealed record NotMuted : UnmuteCase;

    /// <summary>A member holding the role: take it off, then end the mute if one is in force.</summary>
    public sealed record RoleToTakeOff(MemberSnapshot Member, RoleId Role, Option<Mute> Mute)
        : UnmuteCase;

    /// <summary>A mute in force with no role to take off: an absent member's, or one whose role is already off.</summary>
    public sealed record RecordOnly(Mute Mute) : UnmuteCase;

    /// <summary>A member's mute whose role no longer exists anywhere: clear it and explain.</summary>
    public sealed record NoRoleLeft(Mute Mute) : UnmuteCase;

    /// <summary>This case as a <see cref="UnmuteCase" />.</summary>
    public UnmuteCase As() => this;
}
