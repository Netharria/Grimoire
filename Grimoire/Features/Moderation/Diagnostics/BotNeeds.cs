// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared;
using Grimoire.Features.Shared.ChannelLocks;
using Grimoire.Functional.Discord;
using LanguageExt;

namespace Grimoire.Features.Moderation.Diagnostics;

/// <summary>What the bot needs in the server for mutes and locks, and what it may write in a channel. Pure.</summary>
public static class BotNeeds
{
    /// <summary>
    ///     The server permissions mutes and locks need from the bot's role: the text and voice lock sets, its own
    ///     overwrite's allows, and Connect, without which a voice channel can't be edited at all.
    /// </summary>
    public static DiscordPermissions Server =>
        new(DiscordPermission.ViewChannel, DiscordPermission.SendMessages, DiscordPermission.SendThreadMessages,
            DiscordPermission.SendTtsMessages, DiscordPermission.EmbedLinks, DiscordPermission.AddReactions,
            DiscordPermission.ManageMessages, DiscordPermission.Connect, DiscordPermission.Speak);

    /// <summary>
    ///     The bits the bot may allow or deny in the channel's overwrites: every bit when it's an Administrator or its
    ///     own overwrites there (its member's or its roles') allow Manage Roles; otherwise the bits it holds in the
    ///     server or in the channel's category. Nothing on a voice or stage channel where it lacks Connect.
    /// </summary>
    [Pure]
    public static DiscordPermissions CanWrite(GuildLayout layout, ChannelLayout channel)
    {
        var bot = layout.Bot;
        if (bot.Permissions.HasPermission(DiscordPermission.Administrator))
            return DiscordPermissions.All;
        if (IsVoice(channel.Channel.Type)
            && !EffectivePermissions.OfBot(layout, channel).HasPermission(DiscordPermission.Connect))
            return DiscordPermissions.None;
        if (Overwrites.BotAllows(channel.Overwrites, bot).HasPermission(DiscordPermission.ManageRoles))
            return DiscordPermissions.All;

        var inCategory = channel.Channel.Parent.Bind(layout.Channel)
            .Filter(parent => parent.Channel.Type is DiscordChannelType.Category)
            .Map(parent => EffectivePermissions.OfBot(layout, parent))
            .IfNone(DiscordPermissions.None);
        return bot.Permissions | inCategory;
    }

    /// <summary>
    ///     The bits the bot may write in every channel of a group fixed together, so they stay synced: what
    ///     <see cref="CanWrite" /> allows in all of them.
    /// </summary>
    [Pure]
    public static DiscordPermissions CanWriteAll(GuildLayout layout, Seq<ChannelLayout> group) =>
        group.Fold(DiscordPermissions.All, (writable, channel) => writable & CanWrite(layout, channel));

    /// <summary>
    ///     The overwrite as <paramref name="after" /> for the writable bits, and as <paramref name="before" /> for the
    ///     rest.
    /// </summary>
    [Pure]
    public static Overwrite Trim(Overwrite before, Overwrite after, DiscordPermissions writable) =>
        new((after.Allowed & writable) | (before.Allowed & ~writable),
            (after.Denied & writable) | (before.Denied & ~writable));

    /// <summary>The bits whose allow or deny differs between the two overwrites.</summary>
    [Pure]
    public static DiscordPermissions Changed(Overwrite before, Overwrite after) =>
        (before.Allowed & ~after.Allowed) | (after.Allowed & ~before.Allowed)
                                          | (before.Denied & ~after.Denied) | (after.Denied & ~before.Denied);

    /// <summary>Voice and stage channels, which can't be edited without Connect.</summary>
    [Pure]
    public static bool IsVoice(DiscordChannelType type) =>
        type is DiscordChannelType.Voice or DiscordChannelType.Stage;
}
