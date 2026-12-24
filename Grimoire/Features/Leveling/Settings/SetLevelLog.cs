// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using Grimoire.Features.Shared.Commands;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using JetBrains.Annotations;

namespace Grimoire.Features.Leveling.Settings;

internal partial class LevelSettingsCommands
{
    [UsedImplicitly]
    [Command("LogSet")]
    [Description("Set the channel where level-ups are posted.")]
    [RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
    [ModuleGate(Module.Leveling)]
    public Task LogSetAsync(
        CommandContext ctx,
        [Parameter("option")]
        [Description(
            "Select whether to turn log off, use the current channel, or specify a channel"
        )]
        [SlashChoiceProvider<ChannelPickChoices>]
            ChannelPick option,
        [Parameter("channel")]
        [Description("The channel to change the log to.")]
            DiscordChannel? channel = null
    ) => this.SetLogAsync(ctx, option, channel, LevelLogs.LevelUp);

    private Task SetLogAsync(
        CommandContext ctx,
        ChannelPick option,
        DiscordChannel? channel,
        LogChannelKind log
    ) =>
        runner.Run(
            ctx,
            (invocation, call) =>
                LogChannelRequest.Validate(
                    invocation,
                    new LogChannelInput(call, option, Optional(channel).Map(ChannelSnapshot.From)),
                    log
                ),
            LogChannelSetting<CommandRuntime>.Set<LevelingConfig>
        );

    [UsedImplicitly]
    [Command("RewardLogSet")]
    [Description("Set the channel where earned level rewards are posted.")]
    [RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
    [ModuleGate(Module.Leveling)]
    public Task RewardLogSetAsync(
        CommandContext ctx,
        [Parameter("option")]
        [Description(
            "Select whether to turn log off, use the current channel, or specify a channel"
        )]
        [SlashChoiceProvider<ChannelPickChoices>]
            ChannelPick option,
        [Parameter("channel")]
        [Description("The channel to change the log to.")]
            DiscordChannel? channel = null
    ) => this.SetLogAsync(ctx, option, channel, LevelLogs.Rewards);
}

/// <summary>
///     The two leveling logs <c>/LevelSettings LogSet</c> and <c>RewardLogSet</c> point at a channel, through
///     <see cref="LogChannelSetting{RT}" />.
/// </summary>
public static class LevelLogs
{
    public static LogChannelKind LevelUp { get; } =
        new(
            GuildLogType.Leveling,
            "the level-up log",
            LogChannelKind.EmbedNeeds,
            GrimoireColor.DarkPurple
        );

    public static LogChannelKind Rewards { get; } =
        new(
            GuildLogType.LevelRewards,
            "the reward log",
            LogChannelKind.EmbedNeeds,
            GrimoireColor.DarkPurple
        );
}
