// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Moderation;

/// <summary>The mute role setting as a View shows it: off, the role, or a role Discord no longer has.</summary>
public static class MuteRoleLookup<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>Not configured without a lookup; otherwise from the server's layout, cache first.</summary>
    public static Eff<RT, MuteRoleState> Of(GuildId guild, RoleId? setting) =>
        setting is { } role
            ? Discord<RT>.GetLayout(guild).Map(layout => MuteRoleState.Of(Some(role), layout))
            : Eff<RT, MuteRoleState>.Pure(new MuteRoleState.NotConfigured());
}

/// <summary>The configured mute role, as the guild has it now.</summary>
public closed record MuteRoleState
{
    [Pure]
    public static MuteRoleState Of(Option<RoleId> setting, GuildLayout layout) =>
        setting.Match(
            id =>
                layout
                    .Roles.Find(role => role.Id == id)
                    .Match(role => new Present(role).As(), () => new Missing(id).As()),
            () => new NotConfigured().As()
        );

    /// <summary>No mute role is set.</summary>
    public sealed record NotConfigured : MuteRoleState;

    /// <summary>A mute role is set, but Discord no longer has it.</summary>
    public sealed record Missing(RoleId Id) : MuteRoleState;

    public sealed record Present(RoleSnapshot Role) : MuteRoleState;

    /// <summary>This case as a <see cref="MuteRoleState" />.</summary>
    public MuteRoleState As() => this;
}

public static class MuteRoleLookup
{
    /// <summary>"Off", the role's mention, or "deleted role (`id`)".</summary>
    [Pure]
    public static string Text(MuteRoleState state) =>
        state switch
        {
            MuteRoleState.Present present => MentionText.Of(present.Role.Id),
            MuteRoleState.Missing missing => $"deleted role (`{missing.Id.Value}`)",
            MuteRoleState.NotConfigured => "Off",
        };
}
