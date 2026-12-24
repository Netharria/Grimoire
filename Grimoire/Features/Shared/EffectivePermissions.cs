// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Discord;
using LanguageExt;

namespace Grimoire.Features.Shared;

/// <summary>A member's permissions in one channel, worked out from a layout. Pure.</summary>
public static class EffectivePermissions
{
    /// <summary>
    ///     Discord's order for a member: the base, then @everyone's overwrite, then every held role's denies and then
    ///     allows, then the member's own overwrite. Administrator in the base is everything. A member who can't view
    ///     the channel gets nothing in it.
    /// </summary>
    /// <param name="basePermissions">@everyone's permissions and every held role's, from the server's role settings.</param>
    /// <param name="heldRoles">The roles whose overwrites apply. @everyone's is applied whether listed or not.</param>
    /// <param name="member">The member whose own overwrite applies, if any.</param>
    [Pure]
    public static DiscordPermissions In(
        ChannelLayout channel,
        GuildId guild,
        DiscordPermissions basePermissions,
        Seq<RoleId> heldRoles,
        Option<UserId> member
    )
    {
        if (basePermissions.HasPermission(DiscordPermission.Administrator))
            return DiscordPermissions.All;

        var everyone = channel
            .Overwrites.Find(entry =>
                entry.Target is OverwriteTarget.Role(var role) && role.Value == guild.Value
            )
            .Map(entry => entry.Value)
            .IfNone(Overwrite.None);
        var held = channel.Overwrites.Filter(entry =>
            entry.Target is OverwriteTarget.Role(var role)
            && role.Value != guild.Value
            && heldRoles.Exists(id => id == role)
        );
        var denied = held.Fold(DiscordPermissions.None, (all, entry) => all | entry.Value.Denied);
        var allowed = held.Fold(DiscordPermissions.None, (all, entry) => all | entry.Value.Allowed);
        var own = member
            .Bind(user =>
                channel.Overwrites.Find(entry =>
                    entry.Target is OverwriteTarget.Member(var id) && id == user
                )
            )
            .Map(entry => entry.Value)
            .IfNone(Overwrite.None);

        var withEveryone = (basePermissions & ~everyone.Denied) | everyone.Allowed;
        var withRoles = (withEveryone & ~denied) | allowed;
        var resolved = (withRoles & ~own.Denied) | own.Allowed;

        return resolved.HasPermission(DiscordPermission.ViewChannel)
            ? resolved
            : DiscordPermissions.None;
    }

    /// <summary>The bot's permissions in the channel, from the layout's bot member.</summary>
    [Pure]
    public static DiscordPermissions OfBot(GuildLayout layout, ChannelLayout channel) =>
        In(
            channel,
            layout.Guild,
            layout.Bot.Permissions,
            layout.Bot.Roles,
            Some(layout.Bot.User.Id)
        );
}
