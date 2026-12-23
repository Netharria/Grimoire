// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Moderation.Mute;

public sealed record SetMuteRoleInput(ModeratorCallInput Call, RoleSnapshot Role);

/// <summary>Whether the bot could give a role as the mute role. Pure.</summary>
public static class MuteRoleCheck
{
    /// <summary>The role, unless it's @everyone, managed by an integration, or at or above the bot's highest role.</summary>
    [Pure]
    public static Validation<Error, RoleSnapshot> Of(RoleSnapshot role, ModeratorCall call) =>
        role.Id.Value == call.Guild.Value
            ? new Invalid("@everyone can't be the mute role.")
            : role.IsManaged
                ? new Invalid("A role managed by an integration can't be the mute role.")
                : !BotRank.CanGive(call.Acting, role)
                    ? new Invalid(
                        $"{MentionText.Of(role.Id)} is at or above my highest role, so I couldn't give it to anyone.")
                    : Success<Error, RoleSnapshot>(role);
}

/// <summary>A mute role that may be set. Only <see cref="Validate" /> makes one.</summary>
public sealed record SetMuteRoleRequest
{
    private SetMuteRoleRequest(ModeratorCall call, RoleSnapshot role)
    {
        Call = call;
        Role = role;
    }

    public ModeratorCall Call { get; }
    public RoleSnapshot Role { get; }

    /// <summary>Pure: the call, then the role checked against the bot in it.</summary>
    [Pure]
    public static Validation<Error, SetMuteRoleRequest> Validate(Invocation invocation, SetMuteRoleInput input) =>
        ModeratorCall.Of(invocation, input.Call)
            .Bind(call => MuteRoleCheck.Of(input.Role, call).Map(role => new SetMuteRoleRequest(call, role)));
}

public static class SetMuteRole<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(SetMuteRoleRequest request) =>
        Settings<RT>.Update<ModerationConfig>(request.Call,
                moderation => Fin.Succ(moderation with { MuteRole = request.Role.Id }))
            .Map(write => MuteEmbeds.RoleSet(request, write.Match(_ => true, () => false)));
}
