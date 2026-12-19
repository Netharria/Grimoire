// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.


using DSharpPlus.Commands.Processors.SlashCommands.ArgumentModifiers;
using Grimoire.Features.Shared.Commands;
using Grimoire.Settings.Enums;

// ReSharper disable once CheckNamespace
namespace Grimoire.Features.Logging.Settings;

public partial class LogSettingsCommands
{
    public partial class Message
    {
        public enum MessageLogSetting
        {
            [ChoiceDisplayName("Delete Message Log")]
            DeleteLog,

            [ChoiceDisplayName("Bulk Delete Message Log")]
            BulkDeleteLog,

            [ChoiceDisplayName("Edit Message Log")]
            EditLog
        }

        [Command("Set")]
        [RequireModuleEnabled(Module.MessageLog)]
        [Description("Set a Message Log setting.")]
        public async Task SetAsync(
            CommandContext ctx,
            [Parameter("setting")] [Description("The setting to change.")]
            MessageLogSetting logSetting,
            [Parameter("option")]
            [Description("Select whether to turn log off, use the current channel, or specify a channel")]
            ChannelOption option,
            [Parameter("value")] [Description("The channel to change the log setting to.")]
            DiscordChannel? channel = null)
        {
            await ctx.DeferResponseAsync();
            var logType = logSetting switch
            {
                MessageLogSetting.DeleteLog => GuildLogType.MessageDeleted,
                MessageLogSetting.BulkDeleteLog => GuildLogType.BulkMessageDeleted,
                MessageLogSetting.EditLog => GuildLogType.MessageEdited,
                _ => throw new InvariantViolationException("Invalid message log setting.")
            };
            await ChannelSettingCommand.SetAsync(ctx, this._guildLog, option, channel, logSetting.ToString(),
                channelId => this._settingsModule.SetLogChannelSetting(logType, ctx.RequiredGuild.GetGuildId(),
                    ctx.GetModeratorId(), channelId),
                logType is GuildLogType.MessageDeleted or GuildLogType.BulkMessageDeleted
                    ? ChannelSettingCommand.LogWithFilesPermissions
                    : ChannelSettingCommand.LogPermissions);
        }
    }
}
