// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Features.Moderation.Diagnostics;

/// <summary>What the bot needs in the server for mutes and locks. Pure.</summary>
public static class BotNeeds
{
    /// <summary>
    ///     The server permissions mutes and locks need from the bot's role: the text and voice lock sets, its own
    ///     overwrite's allows, and Connect, without which a voice channel can't be edited at all.
    /// </summary>
    public static DiscordPermissions Server =>
        new(
            DiscordPermission.ViewChannel,
            DiscordPermission.SendMessages,
            DiscordPermission.SendThreadMessages,
            DiscordPermission.SendTtsMessages,
            DiscordPermission.EmbedLinks,
            DiscordPermission.AddReactions,
            DiscordPermission.ManageMessages,
            DiscordPermission.Connect,
            DiscordPermission.Speak
        );
}
