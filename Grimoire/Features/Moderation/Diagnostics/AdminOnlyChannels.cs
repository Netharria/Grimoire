// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Shared.Diagnostics;
using Grimoire.Functional.Discord;
using LanguageExt;

namespace Grimoire.Features.Moderation.Diagnostics;

/// <summary>
///     The channels only Administrator and bot roles can see, in the layout's order. A category stands for the
///     channels synced with it, which aren't listed again. Pure.
/// </summary>
public static class AdminOnlyChannels
{
    [Pure]
    public static Seq<ChannelSnapshot> Of(GuildLayout layout)
    {
        var groups = layout.Groups();
        return layout
            .Channels.Filter(channel =>
                IsCounted(channel.Channel.Type)
                && !IsCoveredByCategory(layout, groups, channel)
                && !OthersSee(layout, channel)
            )
            .Map(channel => channel.Channel);
    }

    [Pure]
    private static bool IsCounted(DiscordChannelType type) =>
        type
            is DiscordChannelType.Text
                or DiscordChannelType.News
                or DiscordChannelType.GuildForum
                or DiscordChannelType.GuildMedia
                or DiscordChannelType.Voice
                or DiscordChannelType.Stage
                or DiscordChannelType.Category;

    [Pure]
    private static bool IsCoveredByCategory(
        GuildLayout layout,
        SyncGroups groups,
        ChannelLayout channel
    ) => groups.CategoryOf(channel).Exists(category => !OthersSee(layout, category));

    /// <summary>
    ///     Whether anyone but an Administrator or a bot can see <paramref name="channel" />: @everyone alone, any other
    ///     role on its own, or a member overwrite other than the bot's.
    /// </summary>
    [Pure]
    internal static bool OthersSee(GuildLayout layout, ChannelLayout channel)
    {
        var everyone = layout.Everyone;
        var everyoneOverwrite = RoleOverwrite(channel, everyone.Id);
        var everyoneDenies = everyoneOverwrite.Exists(value => Has(value.Denied));
        var everyoneSees =
            everyoneOverwrite.Exists(value => Has(value.Allowed))
            || (Has(everyone.Permissions) && !everyoneDenies);
        return everyoneSees
            || layout
                .Roles.Filter(role => role.Id != everyone.Id && !IsStaff(role))
                .Exists(role => RoleSees(channel, role, everyone, everyoneDenies))
            || channel.Overwrites.Exists(entry =>
                entry.Target is OverwriteTarget.Member(var user)
                && user != layout.Bot.User.Id
                && Has(entry.Value.Allowed)
            );
    }

    [Pure]
    private static bool RoleSees(
        ChannelLayout channel,
        RoleSnapshot role,
        RoleSnapshot everyone,
        bool everyoneDenies
    )
    {
        var overwrite = RoleOverwrite(channel, role.Id);
        return overwrite.Exists(value => Has(value.Allowed))
            || (
                !overwrite.Exists(value => Has(value.Denied))
                && !everyoneDenies
                && (Has(role.Permissions) || Has(everyone.Permissions))
            );
    }

    [Pure]
    private static Option<Overwrite> RoleOverwrite(ChannelLayout channel, RoleId role) =>
        channel
            .Overwrites.Find(entry => entry.Target is OverwriteTarget.Role(var id) && id == role)
            .Map(entry => entry.Value);

    [Pure]
    private static bool IsStaff(RoleSnapshot role) =>
        role.IsBotRole || role.Permissions.HasPermission(DiscordPermission.Administrator);

    [Pure]
    private static bool Has(DiscordPermissions permissions) =>
        permissions.HasPermission(DiscordPermission.ViewChannel)
        || permissions.HasPermission(DiscordPermission.Administrator);
}
