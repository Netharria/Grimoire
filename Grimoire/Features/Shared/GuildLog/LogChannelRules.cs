// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Discord;
using Grimoire.Settings.Enums;
using LanguageExt;

namespace Grimoire.Features.Shared.GuildLog;

/// <summary>What the bot needs in a log channel, and what it lacks in one. Pure.</summary>
public static class LogChannelRules
{
    /// <summary>
    ///     View Channel, Send Messages and Embed Links, and Attach Files for the logs that send files (message deleted,
    ///     bulk deleted, avatar updated). In a thread, Send Messages in Threads instead of Send Messages. In a voice or
    ///     stage channel's chat, Connect too.
    /// </summary>
    [Pure]
    public static Seq<DiscordPermission> Needs(GuildLogType type, DiscordChannelType channel) =>
        Seq(
            DiscordPermission.ViewChannel,
            IsThread(channel)
                ? DiscordPermission.SendThreadMessages
                : DiscordPermission.SendMessages,
            DiscordPermission.EmbedLinks
        )
        + (SendsFiles(type) ? Seq(DiscordPermission.AttachFiles) : [])
        + (IsVoice(channel) ? Seq(DiscordPermission.Connect) : []);

    [Pure]
    public static bool IsThread(DiscordChannelType type) =>
        type
            is DiscordChannelType.PublicThread
                or DiscordChannelType.PrivateThread
                or DiscordChannelType.NewsThread;

    /// <summary>The logs that attach files: the deleted messages' text and attachments, and the old avatar.</summary>
    [Pure]
    public static bool SendsFiles(GuildLogType type) =>
        type
            is GuildLogType.MessageDeleted
                or GuildLogType.BulkMessageDeleted
                or GuildLogType.AvatarUpdated;

    /// <summary>
    ///     What the bot lacks of <paramref name="needs" /> in the channel (its parent's for a thread), from the layout.
    ///     Without View Channel, only View Channel; in a voice or stage channel without Connect, only Connect (and
    ///     View Channel if that's missing too): Discord refuses everything there until the bot has them. A channel the
    ///     layout doesn't hold, as one the bot can't see, lacks View Channel.
    /// </summary>
    [Pure]
    public static Seq<DiscordPermission> Lacks(
        GuildLayout layout,
        ChannelSnapshot channel,
        Seq<DiscordPermission> needs
    )
    {
        var where = IsThread(channel.Type)
            ? channel.Parent.Bind(layout.Channel)
            : layout.Channel(channel.Id);
        var held = where
            .Map(found =>
                EffectivePermissions.In(
                    found,
                    layout.Guild,
                    layout.Bot.Permissions,
                    layout.Bot.Roles,
                    Some(layout.Bot.User.Id)
                )
            )
            .IfNone(DiscordPermissions.None);
        var missing = needs.Filter(permission => !held.HasPermission(permission));

        var gates = missing.Filter(permission =>
            permission is DiscordPermission.ViewChannel or DiscordPermission.Connect
        );
        return gates.IsEmpty ? missing : gates;
    }

    [Pure]
    private static bool IsVoice(DiscordChannelType type) =>
        type is DiscordChannelType.Voice or DiscordChannelType.Stage;

    /// <summary>Not a category, forum, media or directory channel.</summary>
    [Pure]
    public static bool HoldsMessages(DiscordChannelType type) =>
        type
            is not (
                DiscordChannelType.Category
                or DiscordChannelType.GuildForum
                or DiscordChannelType.GuildMedia
                or DiscordChannelType.Directory
            );
}
