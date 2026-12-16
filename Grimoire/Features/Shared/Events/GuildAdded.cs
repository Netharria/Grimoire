// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.UserLogging;

namespace Grimoire.Features.Shared.Events;

/// <summary>The bot joined a guild: updates the status line and starts tracking the guild's invites.</summary>
internal sealed class GuildAdded(IInviteService inviteService) : IEventHandler<GuildCreatedEventArgs>
{
    public async Task HandleEventAsync(DiscordClient sender, GuildCreatedEventArgs eventArgs)
    {
        await sender.UpdateStatusAsync(new DiscordActivity($"{sender.Guilds.Count} servers.",
            DiscordActivityType.Watching));
        inviteService.UpdateGuildInvites(await eventArgs.Guild.GetGuildInvitesAsync()
                                         ?? new GuildInviteDto { GuildId = eventArgs.Guild.GetGuildId() });
    }
}
