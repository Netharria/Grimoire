// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ContextChecks;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Enums;
using LanguageExt;

namespace Grimoire.Features.Leveling.Settings;

public sealed partial class LevelSettingsCommandGroup
{
    [RequireGuild]
    [RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
    [Command("View")]
    [Description("View the current settings for the leveling module.")]
    public async Task ViewAsync(CommandContext ctx)
    {
        await ctx.DeferResponseAsync();

        var guild = ctx.RequiredGuild;

        if (await this._settingsModule.GetLevelingSettings(guild.GetGuildId())
            is not Fin<LevelingSettingEntry>.Succ { Value: var response })
        {
            await ctx.SendErrorResponseAsync("Could not load the leveling settings. Please try again later.");
            return;
        }

        var moduleEnabled = await this._settingsModule.IsModuleEnabled(Module.Leveling, guild.GetGuildId())
            .OrDefaultDuringMigration(false);
        var levelLogMention = await LogMention(guild, GuildLogType.Leveling);
        var rewardLogMention = await LogMention(guild, GuildLogType.LevelRewards);
        await ctx.ReplyAsync(
            title: "Current Level System Settings",
            message: $"**Module Enabled:** {moduleEnabled}\n" +
                     $"**Text Time:** {response.XpTimeoutPeriod.Value.TotalMinutes} minutes.\n" +
                     $"**Base:** {response.Base}\n" +
                     $"**Modifier:** {response.Modifier}\n" +
                     $"**Reward Amount:** {response.Amount}\n" +
                     $"**Level-up log:** {levelLogMention}\n" +
                     $"**Reward log:** {rewardLogMention}\n");
    }

    private async Task<string> LogMention(DiscordGuild guild, GuildLogType type) =>
        (await this._settingsModule.GetLogChannelSetting(type, guild.GetGuildId())).OrNullDuringMigration()
            is not { } channel
            ? "None"
            : (await guild.GetChannelOrDefaultAsync(channel))?.Mention ?? "Deleted Channel";
}
