// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.ChannelLocks;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Functional.Discord;
using LanguageExt;

namespace Grimoire.Features.Moderation.Diagnostics;

/// <summary>The overwrite changes mutes and locks need, for <c>/Diagnostics Fix</c> to group and write. Pure.</summary>
public static class ModerationChanges
{
    /// <summary>
    ///     In every text, category, forum, media, voice and stage channel: the bot's member overwrite allowing
    ///     <c>BotOverwrite.Allows</c>, and, with the mute role present, the mute role's overwrite denying the channel's
    ///     lock set (a category's: both sets, which the channels synced with it then share).
    /// </summary>
    [Pure]
    public static Seq<ChannelChange> Of(GuildLayout layout, MuteRoleState muteRole)
    {
        var bot = new OverwriteTarget.Member(layout.Bot.User.Id);
        return layout.Channels
            .Filter(channel => IsCovered(channel.Channel.Type))
            .Bind(channel =>
            {
                var id = channel.Channel.Id;
                var botChange = new ChannelChange(id, bot, BotOverwrite.Allows, DiscordPermissions.None,
                    FixPurpose.BotOverwrite);
                return muteRole is MuteRoleState.Present(var role)
                    ? Seq(botChange, new ChannelChange(id, new OverwriteTarget.Role(role.Id), DiscordPermissions.None,
                        LockPermissions.SetFor(channel.Channel.Type), FixPurpose.MuteRoleDeny))
                    : Seq(botChange);
            });
    }

    /// <summary>The channels Fix sets for mutes and locks: every channel a mute or lock acts on.</summary>
    [Pure]
    public static bool IsCovered(DiscordChannelType type) =>
        type is DiscordChannelType.Text or DiscordChannelType.Category or DiscordChannelType.GuildForum
            or DiscordChannelType.GuildMedia or DiscordChannelType.Voice or DiscordChannelType.Stage;
}
