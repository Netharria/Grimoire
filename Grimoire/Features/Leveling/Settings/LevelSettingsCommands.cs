// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ArgumentModifiers;
using DSharpPlus.Commands.ContextChecks;
using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using Grimoire.Features.Shared.Commands;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using JetBrains.Annotations;
using LanguageExt;

namespace Grimoire.Features.Leveling.Settings;

/// <summary>The setting <c>/LevelSettings Set</c> changes: the slash choices, by display name.</summary>
public enum LevelSettingsOptions
{
    [ChoiceDisplayName("Timeout between xp gains in minutes")]
    TextTime,

    [ChoiceDisplayName("Base - linear xp per level modifier")]
    Base,

    [ChoiceDisplayName("Modifier - exponential xp per level modifier")]
    Modifier,

    [ChoiceDisplayName("Amount per xp gain.")]
    Amount
}

/// <summary>
///     <c>/LevelSettings</c>: the shell. Every subcommand needs Manage Server; all but <c>View</c>, which shows whether
///     the module is on, need the Leveling module.
/// </summary>
[Command("LevelSettings")]
[Description("Commands for updating and viewing the server leveling settings.")]
[RequireGuild]
internal sealed class LevelSettingsCommands(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("View")]
    [Description("View the current settings for the leveling module.")]
    [RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
    public Task ViewAsync(CommandContext ctx)
        => runner.Run(ctx,
            (invocation, call) => ModeratorCall.Of(invocation, call),
            ViewLevelSettings<CommandRuntime>.Run);

    [UsedImplicitly]
    [Command("Set")]
    [Description("Set a leveling setting.")]
    [RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
    [ModuleGate(Module.Leveling)]
    public Task SetAsync(CommandContext ctx,
        [Parameter("setting")] [Description("The setting to change.")]
        LevelSettingsOptions setting,
        [MinMaxValue(1, int.MaxValue)] [Parameter("value")] [Description("The value to change the setting to.")]
        int value)
        => runner.Run(ctx,
            (invocation, call) => SetLevelSettingRequest.Validate(invocation,
                new SetLevelSettingInput(call, setting, value)),
            SetLevelSetting<CommandRuntime>.Run);

    [UsedImplicitly]
    [Command("LogSet")]
    [Description("Set the channel where level-ups are posted.")]
    [RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
    [ModuleGate(Module.Leveling)]
    public Task LogSetAsync(CommandContext ctx,
        [Parameter("option")]
        [Description("Select whether to turn log off, use the current channel, or specify a channel")]
        [SlashChoiceProvider<ChannelPickChoices>]
        ChannelPick option,
        [Parameter("channel")] [Description("The channel to change the log to.")]
        DiscordChannel? channel = null)
        => SetLogAsync(ctx, option, channel, LevelLogs.LevelUp);

    [UsedImplicitly]
    [Command("RewardLogSet")]
    [Description("Set the channel where earned level rewards are posted.")]
    [RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
    [ModuleGate(Module.Leveling)]
    public Task RewardLogSetAsync(CommandContext ctx,
        [Parameter("option")]
        [Description("Select whether to turn log off, use the current channel, or specify a channel")]
        [SlashChoiceProvider<ChannelPickChoices>]
        ChannelPick option,
        [Parameter("channel")] [Description("The channel to change the log to.")]
        DiscordChannel? channel = null)
        => SetLogAsync(ctx, option, channel, LevelLogs.Rewards);

    private Task SetLogAsync(CommandContext ctx, ChannelPick option, DiscordChannel? channel, LogChannelKind log)
        => runner.Run(ctx,
            (invocation, call) => LogChannelRequest.Validate(invocation,
                new LogChannelInput(call, option, Optional(channel).Map(ChannelSnapshot.From)), log),
            LogChannelSetting<CommandRuntime>.Set<LevelingConfig>);
}
