// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Discord;

namespace Grimoire.Features.Shared.Diagnostics;

/// <summary>
///     The overwrite <c>/Diagnostics Fix</c> gives the bot itself on each channel, so it can still lock and reply
///     there. Pure.
/// </summary>
public static class BotOverwrite
{
    /// <summary>
    ///     The bot's overwrite with <see cref="Allows" /> added; everything else in it stays, a Manage Roles allow a
    ///     person gave it included.
    /// </summary>
    [Pure]
    public static Overwrite Merge(Overwrite existing) =>
        new(existing.Allowed | Allows, existing.Denied & ~Allows);

    /// <summary>View Channel, Send Messages, Embed Links, Add Reactions and Manage Messages.</summary>
    public static DiscordPermissions Allows =>
        new(
            DiscordPermission.ViewChannel,
            DiscordPermission.SendMessages,
            DiscordPermission.EmbedLinks,
            DiscordPermission.AddReactions,
            DiscordPermission.ManageMessages
        );
}
