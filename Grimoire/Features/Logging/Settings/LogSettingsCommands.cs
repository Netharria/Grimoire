// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ContextChecks;
using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;

namespace Grimoire.Features.Logging.Settings;

[Command("Log")]
[Description("View or change the settings of the Logging Modules.")]
[RequireGuild]
[RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
public partial class LogSettingsCommands
{
    /// <summary>How a View command shows one log's channel: None, its mention, or Deleted Channel.</summary>
    private static async Task<string> DescribeLogChannelAsync(SettingsModule settingsModule, DiscordGuild guild,
        GuildLogType logType)
        => await settingsModule.GetLogChannelSetting(logType, guild.GetGuildId()).OrNullDuringMigration() is not
            { } channelId
            ? "None"
            : (await guild.GetChannelOrDefaultAsync(channelId))?.Mention ?? "Deleted Channel";

    [Command("Message")]
    [Description("View or change the Message Log Module Settings.")]
    public partial class Message(SettingsModule settingsModule, GuildLog guildLog, CommandRunner runner)
    {
        private readonly GuildLog _guildLog = guildLog;
        private readonly SettingsModule _settingsModule = settingsModule;
    }

    [RequireModuleEnabled(Module.UserLog)]
    [Command("User")]
    [Description("View or change the User Log Module Settings.")]
    public partial class User(SettingsModule settingsModule, GuildLog guildLog)
    {
        private readonly GuildLog _guildLog = guildLog;
        private readonly SettingsModule _settingsModule = settingsModule;
    }
}
