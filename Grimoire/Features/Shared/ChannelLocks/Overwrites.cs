// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Discord;
using LanguageExt;

namespace Grimoire.Features.Shared.ChannelLocks;

/// <summary>The overwrites' parts a lock reads. Pure.</summary>
public static class Overwrites
{
    /// <summary>@everyone's overwrite (the role whose id is the guild's); None/None when the channel has none.</summary>
    [Pure]
    public static Overwrite Everyone(Seq<OverwriteSnapshot> overwrites, GuildId guild) =>
        overwrites
            .Find(entry =>
                entry.Target is OverwriteTarget.Role(var role) && role.Value == guild.Value
            )
            .Map(entry => entry.Value)
            .IfNone(Overwrite.None);

    /// <summary>What the bot's own overwrites allow: its member's and its roles'.</summary>
    [Pure]
    public static DiscordPermissions BotAllows(
        Seq<OverwriteSnapshot> overwrites,
        MemberSnapshot bot
    ) =>
        overwrites
            .Filter(entry =>
                entry.Target switch
                {
                    OverwriteTarget.Member(var user) => user == bot.User.Id,
                    OverwriteTarget.Role(var role) => bot.Roles.Exists(held => held == role),
                }
            )
            .Fold(DiscordPermissions.None, (allows, entry) => allows | entry.Value.Allowed);
}
