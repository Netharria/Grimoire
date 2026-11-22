// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Commands.ContextChecks;
using DSharpPlus.Exceptions;
using Grimoire.Features.Moderation.Diagnostics;
using Grimoire.Features.Moderation.Lock;
using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Functional.Discord;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using JetBrains.Annotations;
using Microsoft.Extensions.Logging;

namespace Grimoire.Features.Moderation.Mute.Commands;

[UsedImplicitly]
[RequireGuild]
[RequireModuleEnabled(Module.Moderation)]
[RequireUserGuildPermissions(DiscordPermission.ManageGuild)]
[RequirePermissions([DiscordPermission.ManageRoles], [])]
[Command("Mutes")]
[Description("Manages the mute role settings.")]
public sealed partial class MuteAdminCommands(SettingsModule settingsModule, GuildLog guildLog)
{
    private readonly GuildLog _guildLog = guildLog;
    private readonly SettingsModule _settingsModule = settingsModule;

    /// <summary>Follows up a mute role create or refresh with a report on where mutes might still not work.</summary>
    private async Task PublishDiagnosticsAsync(CommandContext ctx, DiscordGuild guild, RoleId muteRoleId)
    {
        try
        {
            // Channel updates from the permission changes arrive over the gateway, so give the cache a moment.
            await Task.Delay(TimeSpan.FromSeconds(2));
            var ignores = await this._settingsModule.GetDiagnosticsIgnores(guild.GetGuildId());
            await ctx.FollowupAsync(DiagnosticsResponse.Build(guild, muteRoleId, ignores));
        }
        catch (DiscordException ex)
        {
            LogDiagnosticsFailed(ctx.Client.Logger, ex, guild.Id);
        }
    }

    [LoggerMessage(LogLevel.Warning, "Could not publish moderation diagnostics for guild {GuildId}")]
    private static partial void LogDiagnosticsFailed(ILogger logger, Exception exception, ulong guildId);

    /// <summary>
    ///     On each channel: the bot's own overwrite first (spec 3.5, section 2.7), so the mute role's can deny what the
    ///     bot itself lacks, then the mute role's. A channel where either failed is reported.
    /// </summary>
    private static async IAsyncEnumerable<OverwriteChannelResult> SetMuteRolePermissionsAsync(DiscordGuild guild,
        DiscordRole role)
    {
        foreach (var (_, channel) in guild.Channels)
            switch (channel.Type)
            {
                // Announcement channels are moderator only and threads inherit from their parent, so both are skipped.
                case DiscordChannelType.Text
                    or DiscordChannelType.Category
                    or DiscordChannelType.GuildForum
                    or DiscordChannelType.GuildMedia:
                    yield return Both(channel, await OverwriteBotAsync(channel, guild.CurrentMember),
                        await OverwriteChannelAsync(channel, role, PermissionValues.LockPermissions));
                    break;
                case DiscordChannelType.Voice or DiscordChannelType.Stage:
                    yield return Both(channel, await OverwriteBotAsync(channel, guild.CurrentMember),
                        await OverwriteChannelAsync(channel, role, PermissionValues.VoiceLockPermissions));
                    break;
            }
    }

    private static OverwriteChannelResult Both(DiscordChannel channel, OverwriteChannelResult bot,
        OverwriteChannelResult muteRole) =>
        new() { WasSuccessful = bot.WasSuccessful && muteRole.WasSuccessful, Channel = channel };

    /// <summary>
    ///     The bot's member overwrite allows what locks and mutes need (<see cref="BotOverwrite" />, spec 3.5 OQ-10),
    ///     keeping whatever else it says. Already set: no request.
    /// </summary>
    private static async Task<OverwriteChannelResult> OverwriteBotAsync(DiscordChannel channel, DiscordMember bot)
    {
        var existing = channel.PermissionOverwrites.FirstOrDefault(x => x.Id == bot.Id);
        var current = new Overwrite(existing?.Allowed ?? DiscordPermissions.None,
            existing?.Denied ?? DiscordPermissions.None);
        if (BotOverwrite.IsSet(current))
            return new OverwriteChannelResult { WasSuccessful = true, Channel = channel };

        var merged = BotOverwrite.Merge(current);
        return await DiscordRetryPolicy.RetryDiscordRead(async _ =>
        {
            await channel.AddOverwriteAsync(bot, merged.Allowed, merged.Denied,
                "So locks and mutes work in this channel");
            return new OverwriteChannelResult { WasSuccessful = true, Channel = channel };
        }, new OverwriteChannelResult { WasSuccessful = false, Channel = channel });
    }

    /// <summary>Denies <paramref name="mutedPermissions" /> to the role, keeping whatever else its overwrite says.</summary>
    private static async Task<OverwriteChannelResult> OverwriteChannelAsync(DiscordChannel channel, DiscordRole role,
        DiscordPermissions mutedPermissions)
    {
        var existing = channel.PermissionOverwrites.FirstOrDefault(x => x.Id == role.Id);
        return await DiscordRetryPolicy.RetryDiscordRead(async _ =>
        {
            await channel.AddOverwriteAsync(role,
                (existing?.Allowed ?? DiscordPermissions.None) - mutedPermissions,
                (existing?.Denied ?? DiscordPermissions.None) + mutedPermissions);
            return new OverwriteChannelResult { WasSuccessful = true, Channel = channel };
        }, new OverwriteChannelResult { WasSuccessful = false, Channel = channel });
    }
}
