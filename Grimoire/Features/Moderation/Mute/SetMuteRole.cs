// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared;
using Grimoire.Features.Shared.GuildLog;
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

namespace Grimoire.Features.Moderation.Mute;

public partial class MuteAdminCommands
{
    [UsedImplicitly]
    [Command("Set")]
    [Description("Sets the role that is used for muting users.")]
    public Task SetMuteRoleAsync(
        CommandContext ctx,
        [Parameter("role")] [Description("The role to use for muting users.")] DiscordRole role
    ) =>
        runner.Run(
            ctx,
            (invocation, call) =>
                SetMuteRoleRequest.Validate(
                    invocation,
                    new SetMuteRoleInput(
                        call,
                        RoleSnapshot.From(ctx.RequiredGuild.GetGuildId(), role)
                    )
                ),
            SetMuteRole<CommandRuntime>.Run
        );
}

public sealed record SetMuteRoleInput(ModeratorCallInput Call, RoleSnapshot Role);

/// <summary>A mute role that may be set. Only <see cref="Validate" /> makes one.</summary>
public sealed record SetMuteRoleRequest
{
    private SetMuteRoleRequest(ModeratorCall call, RoleSnapshot role)
    {
        this.Call = call;
        this.Role = role;
    }

    public ModeratorCall Call { get; }
    public RoleSnapshot Role { get; }

    /// <summary>Pure: the call, then the role checked against the invoker and the bot in it, applicatively.</summary>
    [Pure]
    public static Validation<Error, SetMuteRoleRequest> Validate(
        Invocation invocation,
        SetMuteRoleInput input
    ) =>
        ModeratorCall
            .Of(invocation, input.Call)
            .Bind(call =>
                (InvokerRank.CanGive(call.Acting, input.Role), MuteRoleCheck.Of(input.Role, call))
                    .Apply((_, role) => new SetMuteRoleRequest(call, role))
                    .As()
            );
}

/// <summary>Whether the bot could give a role as the mute role. Pure.</summary>
public static class MuteRoleCheck
{
    /// <summary>The role, unless it's @everyone, managed by an integration, or at or above the bot's highest role.</summary>
    [Pure]
    public static Validation<Error, RoleSnapshot> Of(RoleSnapshot role, ModeratorCall call) =>
        role.Id.Value == call.Guild.Value ? new Invalid("@everyone can't be the mute role.")
        : role.IsManaged ? new Invalid("A role managed by an integration can't be the mute role.")
        : !BotRank.CanGive(call.Acting, role)
            ? new Invalid(
                $"{MentionText.Of(role.Id)} is at or above my highest role, so I couldn't give it to anyone."
            )
        : Success<Error, RoleSnapshot>(role);
}

public static class SetMuteRole<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(SetMuteRoleRequest request) =>
        Settings<RT>
            .Update<ModerationConfig>(request.Call, moderation =>
                Fin.Succ(moderation with { MuteRole = request.Role.Id })
            )
            .Map(write => SetMuteRole.RoleSet(request, write.Match(_ => true, () => false)));
}

public static class SetMuteRole
{
    /// <summary>
    ///     <c>/Mutes Set</c>'s reply: green and logged with who set it when it changed, pointing at
    ///     <c>/Diagnostics Fix</c>; yellow, saying it's already so, when it didn't.
    /// </summary>
    [Pure]
    public static Reply RoleSet(SetMuteRoleRequest request, bool changed)
    {
        var role = MentionText.Of(request.Role.Id);
        return changed
            ? Reply
                .Of(
                    GrimoireColor.Green,
                    $"Will now use {role} for muting members. Run `/Diagnostics Fix` so it's denied in every channel."
                )
                .Logged(
                    GuildLogMessage.Text(
                        request.Call.Guild,
                        GuildLogType.Moderation,
                        request.Call.At,
                        $"{MentionText.Of(request.Call.Acting.Moderator)} set the mute role to {role}.",
                        GrimoireColor.Purple
                    )
                )
            : Reply.Of(GrimoireColor.Yellow, $"{role} is already the mute role.");
    }
}
