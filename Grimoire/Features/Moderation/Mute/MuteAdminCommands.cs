// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ContextChecks;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Enums;
using JetBrains.Annotations;

namespace Grimoire.Features.Moderation.Mute;

[UsedImplicitly]
[RequireGuild]
[RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
[RequirePermissions([DiscordPermission.ManageRoles], [])]
[ModuleGate(Module.Moderation)]
[Command("Mutes")]
[Description("Manages the mute role settings.")]
public sealed partial class MuteAdminCommands(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("View")]
    [Description("View the current configured mute role and any active mutes.")]
    [PrivateReply]
    public Task ViewMutesAsync(CommandContext ctx)
        => runner.Run(ctx,
            (invocation, call) => ModeratorCall.Of(invocation, call),
            ViewMutes<CommandRuntime>.Run);

    [UsedImplicitly]
    [Command("Set")]
    [Description("Sets the role that is used for muting users.")]
    public Task SetMuteRoleAsync(
        CommandContext ctx,
        [Parameter("role")] [Description("The role to use for muting users.")]
        DiscordRole role)
        => runner.Run(ctx,
            (invocation, call) => SetMuteRoleRequest.Validate(invocation,
                new SetMuteRoleInput(call, RoleSnapshot.From(ctx.RequiredGuild.GetGuildId(), role))),
            SetMuteRole<CommandRuntime>.Run);
}
