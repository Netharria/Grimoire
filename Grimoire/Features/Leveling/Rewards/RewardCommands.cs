// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ArgumentModifiers;
using DSharpPlus.Commands.ContextChecks;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Enums;
using JetBrains.Annotations;

namespace Grimoire.Features.Leveling.Rewards;

/// <summary><c>/Rewards</c>: the shell. Every subcommand needs Manage Server and the Leveling module.</summary>
[Command("Rewards")]
[Description("Commands for updating and viewing the server rewards.")]
[RequireGuild]
[ModuleGate(Module.Leveling)]
internal sealed class RewardCommands(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("Add")]
    [Description("Adds or updates rewards for the server.")]
    [RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
    public Task AddAsync(CommandContext ctx,
        [Parameter("role")] [Description("The role to be added as a reward.")]
        DiscordRole role,
        [MinMaxValue(RewardEntry.MinimumLevel, int.MaxValue)]
        [Parameter("level")]
        [Description("The level the reward is awarded at.")]
        int level,
        [MinMaxLength(maxLength: 4096)]
        [RemainingText]
        [Parameter("message")]
        [Description("The message to send to users when they earn a reward. Discord Markdown applies.")]
        string? message = null)
        => runner.Run(ctx,
            (invocation, call) => AddRewardRequest.Validate(invocation,
                new AddRewardInput(call, RoleSnapshot.From(ctx.RequiredGuild.GetGuildId(), role), level, message)),
            AddReward<CommandRuntime>.Run);

    [UsedImplicitly]
    [Command("Remove")]
    [Description("Removes a reward from the server.")]
    [RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
    public Task RemoveAsync(CommandContext ctx,
        [Parameter("role")] [Description("The role to be removed as a reward.")]
        DiscordRole role)
        => runner.Run(ctx,
            (invocation, call) => ModeratorCall.Of(invocation, call)
                .Map(validated => new RemoveRewardRequest(validated, role.GetRoleId())),
            RemoveReward<CommandRuntime>.Run);

    [UsedImplicitly]
    [Command("View")]
    [Description("Displays all rewards on this server.")]
    [RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
    public Task ViewAsync(CommandContext ctx)
        => runner.Run(ctx,
            (invocation, call) => ModeratorCall.Of(invocation, call),
            ViewRewards<CommandRuntime>.Run);
}
