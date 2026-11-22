// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ArgumentModifiers;
using DSharpPlus.Commands.ContextChecks;
using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Enums;
using JetBrains.Annotations;

namespace Grimoire.Features.Moderation.Mute;

/// <summary>
///     <c>/Mute</c>: the shell (spec 3.4). It copies what the core needs and hands it to the runner. It takes any user,
///     not only a member, so someone who left can be muted for when they return (TD-4, OQ-4).
/// </summary>
[RequireGuild]
[ModuleGate(Module.Moderation)]
[RequireUserGuildPermissions(DiscordPermission.ManageMessages)]
[RequirePermissions([DiscordPermission.ManageRoles], [])]
internal sealed class MuteCommand(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Mute")]
    [Description("Mutes a user for a specified amount of time.")]
    public Task MuteAsync(CommandContext ctx,
        [Parameter("user")] [Description("The user to mute.")]
        DiscordUser user,
        // One length for slash and text (owner, 2026-11-21): "5m", "2h", "7d" or "5 minutes".
        [SlashAutoCompleteProvider<DurationAutoCompleteProvider>]
        [Parameter("duration")]
        [Description("How long the mute lasts, such as 10m, 2h or 7d (up to 36500 of a unit).")]
        DurationText duration,
        [MinMaxLength(maxLength: 1000)] [RemainingText] [Parameter("reason")] [Description("The reason for the mute.")]
        string? reason = null)
        => runner.Run(ctx,
            invocation => MuteRequest.Validate(invocation,
                new MuteInput(UserSnapshot.From(user), ActingMembers.From(ctx), ctx.RequiredGuild.Name, duration.Value,
                    reason)),
            MuteMember<CommandRuntime>.Run);
}

/// <summary><c>/Unmute</c>: the shell (spec 3.4). It takes any user, so a waiting mute can be cancelled (OQ-4).</summary>
[RequireGuild]
[ModuleGate(Module.Moderation)]
[RequireUserGuildPermissions(DiscordPermission.ManageMessages)]
[RequirePermissions([DiscordPermission.ManageRoles], [])]
internal sealed class UnmuteCommand(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Unmute")]
    [Description("Unmutes a user.")]
    public Task UnmuteAsync(CommandContext ctx,
        [Parameter("user")] [Description("The user to unmute.")]
        DiscordUser user)
        => runner.Run(ctx,
            invocation => UnmuteRequest.Validate(invocation,
                new UnmuteInput(UserSnapshot.From(user), ctx.RequiredGuild.Name, ctx.User.Username)),
            UnmuteMember<CommandRuntime>.Run);
}
