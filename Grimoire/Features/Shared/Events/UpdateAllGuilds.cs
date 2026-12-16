// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.UserLogging;

namespace Grimoire.Features.Shared.Events;

/// <summary>The guild download finished: updates the status line and starts tracking every guild's invites.</summary>
internal sealed class UpdateAllGuilds(IInviteService inviteService) : IEventHandler<GuildDownloadCompletedEventArgs>
{
    public async Task HandleEventAsync(DiscordClient sender, GuildDownloadCompletedEventArgs eventArgs)
    {
        await sender.UpdateStatusAsync(new DiscordActivity($"{sender.Guilds.Count} servers.",
            DiscordActivityType.Watching));

        var guildInvites = new List<GuildInviteDto>();
        foreach (var guild in eventArgs.Guilds)
            guildInvites.Add(await guild.Value.GetGuildInvitesAsync()
                             ?? new GuildInviteDto { GuildId = guild.Value.GetGuildId() });

        inviteService.UpdateAllInvites(guildInvites);
    }
}
