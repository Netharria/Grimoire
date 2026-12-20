// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using DSharpPlus.Commands.ContextChecks;
using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using Grimoire.Features.Shared.Commands;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using JetBrains.Annotations;
using LanguageExt;

namespace Grimoire.Features.Shared.GeneralSettings;

[Command("GeneralSettings")]
[Description("Change the settings of the General Module.")]
[RequireGuild]
[RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
internal sealed class GeneralSettingsCommands(CommandRunner runner)
{
    [UsedImplicitly]
    [Command("View")]
    [Description("View the current general settings for this server.")]
    [PrivateReply]
    public Task ViewAsync(CommandContext ctx)
        => runner.Run(ctx,
            (invocation, call) => ModeratorCall.Of(invocation, call),
            ViewGeneralSettings<CommandRuntime>.Run);

    [UsedImplicitly]
    [Command("ModLogChannel")]
    [Description("Set the moderation log channel.")]
    public Task SetAsync(
        CommandContext ctx,
        [Parameter("option")]
        [Description("Select whether to turn log off, use the current channel, or specify a channel.")]
        [SlashChoiceProvider<ChannelPickChoices>]
        ChannelPick option,
        [Parameter("channel")] [Description("The channel to send the logs to.")]
        DiscordChannel? channel = null)
        => runner.Run(ctx,
            (invocation, call) => LogChannelRequest.Validate(invocation,
                new LogChannelInput(call, option, Optional(channel).Map(ChannelSnapshot.From)),
                GeneralLogs.Moderation),
            LogChannelSetting<CommandRuntime>.Set<GeneralConfig>);

    [UsedImplicitly]
    [Command("UserCommands")]
    [Description("Set the channel where some commands are visible for non moderators.")]
    public Task SetUserCommandChannelAsync(
        CommandContext ctx,
        [Parameter("option")]
        [Description("Select whether to turn it off, use the current channel, or specify a channel.")]
        [SlashChoiceProvider<ChannelPickChoices>]
        ChannelPick option,
        [Parameter("channel")] [Description("The channel where members' commands are answered publicly.")]
        DiscordChannel? channel = null)
        => runner.Run(ctx,
            (invocation, call) => UserCommandChannelRequest.Validate(invocation,
                new LogChannelInput(call, option, Optional(channel).Map(ChannelSnapshot.From))),
            SetUserCommandChannel<CommandRuntime>.Run);
}
