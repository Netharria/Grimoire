// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;

namespace Grimoire.Features.Moderation.SinAdmin.Commands;

internal sealed partial class ModSettings
{
    /// <summary>
    ///     Shows the moderation settings, including whether the module is enabled. Runs while the module is off.
    /// </summary>
    [Command("View")]
    [Description("View the current moderation settings for this server.")]
    public async Task ViewSettingsAsync(CommandContext ctx)
    {
        await ctx.DeferPrivateAsync();

        var guild = ctx.RequiredGuild;

        var autoPardonAfter = await this._settingsModule.GetAutoPardonDuration(guild.GetGuildId())
            .OrDefaultDuringMigration(SettingsModule.DefaultAutoPardonDuration);
        var banLogChannel = await this._settingsModule.GetLogChannelSetting(GuildLogType.PublicModeration,
            guild.GetGuildId()).OrNullDuringMigration();
        var moduleEnabled = await this._settingsModule.IsModuleEnabled(Module.Moderation, guild.GetGuildId())
            .OrDefaultDuringMigration(false);

        var banLog = banLogChannel is null
            ? "None"
            : ChannelExtensions.Mention(banLogChannel);

        var autoPardonString =
            autoPardonAfter.Days % 365 == 0
                ? $"{autoPardonAfter.Days / 365} years"
                : autoPardonAfter.Days % 30 == 0
                    ? $"{autoPardonAfter.Days / 30} months"
                    : $"{autoPardonAfter.Days} days";

        await ctx.ReplyAsync(
            title: "Current moderation System Settings",
            message: $"**Module Enabled:** {moduleEnabled}\n" +
                     $"**Auto Pardon Duration:** {autoPardonString}\n" +
                     $"**Ban Log:** {banLog}\n");
    }
}
