// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Discord;
using LanguageExt;

namespace Grimoire.Features.Shared.ChannelLocks;

/// <summary>What a lock acts on. Only <see cref="Of" /> makes one, from the channel's type.</summary>
public closed record LockTarget
{
    public abstract ChannelSnapshot Snapshot { get; init; }

    [Pure]
    public static Validation<Error, LockTarget> Of(ChannelSnapshot channel) =>
        channel.Type switch
        {
            DiscordChannelType.Text
            or DiscordChannelType.Category
            or DiscordChannelType.GuildForum
            or DiscordChannelType.Voice
            or DiscordChannelType.Stage => Success<Error, LockTarget>(
                new Channel(channel, LockPermissions.SetFor(channel.Type))
            ),
            DiscordChannelType.PublicThread or DiscordChannelType.PrivateThread => Success<
                Error,
                LockTarget
            >(new Thread(channel)),
            _ => Fail<Error, LockTarget>(new Invalid($"I can't lock {KindOf(channel.Type)}.")),
        };

    [Pure]
    private static string KindOf(DiscordChannelType type) =>
        type switch
        {
            DiscordChannelType.News => "announcement channels",
            DiscordChannelType.NewsThread => "announcement threads",
            DiscordChannelType.GuildMedia => "media channels",
            DiscordChannelType.Private or DiscordChannelType.Group => "direct messages",
            _ => "that kind of channel",
        };

    /// <summary>A text, voice, stage, forum or category channel: locked through @everyone's overwrite.</summary>
    public sealed record Channel(ChannelSnapshot Snapshot, DiscordPermissions LockSet) : LockTarget;

    /// <summary>A public or private thread: locked by deleting what's posted.</summary>
    public sealed record Thread(ChannelSnapshot Snapshot) : LockTarget;

    /// <summary>This case as a <see cref="LockTarget" />.</summary>
    public LockTarget As() => this;
}

/// <summary>
///     The lock's permission rules. Pure. A lock changes only @everyone's overwrite, and only the lock set's bits in
///     it: every other bit, before, during and after, stays as the server has it.
/// </summary>
public static class LockPermissions
{
    /// <summary>What a lock denies on text channels, threads and forums.</summary>
    public static DiscordPermissions TextSet =>
        new(
            DiscordPermission.SendMessages,
            DiscordPermission.SendThreadMessages,
            DiscordPermission.SendTtsMessages,
            DiscordPermission.AddReactions
        );

    /// <summary>
    ///     What a lock or a mute denies on voice and stage channels: Connect and Speak, and what the text set denies,
    ///     apart from Send Thread Messages.
    /// </summary>
    public static DiscordPermissions VoiceSet =>
        new(
            DiscordPermission.Connect,
            DiscordPermission.Speak,
            DiscordPermission.SendMessages,
            DiscordPermission.SendTtsMessages,
            DiscordPermission.AddReactions
        );

    /// <summary>
    ///     What a lock denies on a channel of this type: the voice set on voice and stage channels, both sets on a
    ///     category, whose overwrite reaches the text and voice channels synced to it, and the text set otherwise.
    /// </summary>
    [Pure]
    public static DiscordPermissions SetFor(DiscordChannelType type) =>
        type switch
        {
            DiscordChannelType.Voice or DiscordChannelType.Stage => VoiceSet,
            DiscordChannelType.Category => TextSet | VoiceSet,
            _ => TextSet,
        };

    /// <summary>The lock set denied, and no longer allowed; every other bit as it is.</summary>
    [Pure]
    public static Overwrite Locked(Overwrite current, DiscordPermissions lockSet) =>
        new(current.Allowed & ~lockSet, current.Denied | lockSet);

    /// <summary>
    ///     The permission the bot lacks to lock or unlock the target, or None. An administrator lacks nothing.
    ///     Otherwise the bot needs View Channel in the target, and Connect too in a voice or stage channel; a thread then
    ///     needs Manage Messages; a channel needs Manage Roles, and each lock bit in the server or the parent category
    ///     unless the bot's own overwrites in the target allow Manage Roles.
    /// </summary>
    /// <param name="inTarget">The bot's permissions in the target, overwrites included.</param>
    /// <param name="inServer">The bot's permissions from its roles, with no channel's overwrites.</param>
    /// <param name="inParent">The bot's permissions in the target's category, when it has one.</param>
    /// <param name="botOverwriteAllows">What the bot's own overwrites in the target allow (its member's and roles').</param>
    [Pure]
    public static Option<DiscordPermission> BotLacks(
        LockTarget target,
        DiscordPermissions inTarget,
        DiscordPermissions inServer,
        Option<DiscordPermissions> inParent,
        DiscordPermissions botOverwriteAllows
    )
    {
        if (inServer.HasPermission(DiscordPermission.Administrator))
            return None;
        if (!inTarget.HasPermission(DiscordPermission.ViewChannel))
            return DiscordPermission.ViewChannel;
        if (
            target.Snapshot.Type is DiscordChannelType.Voice or DiscordChannelType.Stage
            && !inTarget.HasPermission(DiscordPermission.Connect)
        )
            return DiscordPermission.Connect;

        return target switch
        {
            LockTarget.Thread => inTarget.HasPermission(DiscordPermission.ManageMessages)
                ? None
                : DiscordPermission.ManageMessages,
            LockTarget.Channel channel => !inTarget.HasPermission(DiscordPermission.ManageRoles)
                ? DiscordPermission.ManageRoles
            : botOverwriteAllows.HasPermission(DiscordPermission.ManageRoles) ? None
            : toSeq(channel.LockSet)
                .Find(bit =>
                    !inServer.HasPermission(bit)
                    && !inParent.Exists(parent => parent.HasPermission(bit))
                ),
        };
    }
}
