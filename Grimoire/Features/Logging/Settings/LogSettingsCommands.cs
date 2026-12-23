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
using Grimoire.Settings.Enums;
using JetBrains.Annotations;

namespace Grimoire.Features.Logging.Settings;

[Command("Log")]
[Description("View or change the settings of the Logging Modules.")]
[RequireGuild]
[RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
public partial class LogSettingsCommands
{
    [Command("Message")]
    [Description("View or change the Message Log Module Settings.")]
    public partial class Message(CommandRunner runner)
    {
        [UsedImplicitly]
        [Command("Set")]
        [ModuleGate(Module.MessageLog)]
        [Description("Set a Message Log setting.")]
        public Task SetAsync(
            CommandContext ctx,
            [Parameter("setting")]
            [Description("The setting to change.")]
                MessageLogSetting logSetting,
            [Parameter("option")]
            [Description(
                "Select whether to turn log off, use the current channel, or specify a channel"
            )]
            [SlashChoiceProvider<ChannelPickChoices>]
                ChannelPick option,
            [Parameter("value")]
            [Description("The channel to change the log setting to.")]
                DiscordChannel? channel = null
        ) =>
            runner.Run(
                ctx,
                (invocation, call) =>
                    LogChannelRequest.Validate(
                        invocation,
                        new LogChannelInput(
                            call,
                            option,
                            Optional(channel).Map(ChannelSnapshot.From)
                        ),
                        MessageLogs.Of(logSetting)
                    ),
                LogChannelSetting<CommandRuntime>.Set<MessageLogConfig>
            );
    }

    [Command("User")]
    [Description("View or change the User Log Module Settings.")]
    public partial class User(CommandRunner runner)
    {
        [UsedImplicitly]
        [Command("Set")]
        [ModuleGate(Module.UserLog)]
        [Description("Set a User Log setting.")]
        public Task SetAsync(
            CommandContext ctx,
            [Parameter("setting")]
            [Description("The setting to change.")]
                UserLogSetting logSetting,
            [Parameter("option")]
            [Description(
                "Select whether to turn log off, use the current channel, or specify a channel"
            )]
            [SlashChoiceProvider<ChannelPickChoices>]
                ChannelPick option,
            [Parameter("value")]
            [Description("The channel to change the log setting to.")]
                DiscordChannel? channel = null
        ) =>
            runner.Run(
                ctx,
                (invocation, call) =>
                    LogChannelRequest.Validate(
                        invocation,
                        new LogChannelInput(
                            call,
                            option,
                            Optional(channel).Map(ChannelSnapshot.From)
                        ),
                        UserLogs.Of(logSetting)
                    ),
                LogChannelSetting<CommandRuntime>.Set<UserLogConfig>
            );
    }
}
