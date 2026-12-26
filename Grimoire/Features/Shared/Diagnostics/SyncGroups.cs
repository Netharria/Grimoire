// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Discord;
using LanguageExt;

namespace Grimoire.Features.Shared.Diagnostics;

/// <summary>A layout's sync groups, as members of the layout.</summary>
public static class LayoutSync
{
    extension(GuildLayout layout)
    {
        /// <summary>Which channels are synced with which category, worked out once for the whole layout.</summary>
        [Pure]
        public SyncGroups Groups() => SyncGroups.Of(layout);

        /// <summary>The channel's category, when the channel is synced with it (<see cref="SyncGroups" />).</summary>
        [Pure]
        public Option<ChannelLayout> SyncedCategory(ChannelLayout channel) =>
            layout.Groups().CategoryOf(channel);

        /// <summary>Where a change to this channel's overwrites is made (<see cref="SyncGroups.For" />).</summary>
        [Pure]
        public Seq<ChannelLayout> FixedTogether(ChannelLayout channel) =>
            layout.Groups().For(channel);
    }
}

/// <summary>
///     The channels synced with each category: those that hold exactly the category's overwrites, in any order.
///     Discord's API has no sync flag; its client shows a channel as synced by the same comparison.
/// </summary>
public sealed record SyncGroups(
    HashMap<ChannelId, ChannelLayout> Categories,
    HashMap<ChannelId, Seq<ChannelLayout>> Synced
)
{
    [Pure]
    public static SyncGroups Of(GuildLayout layout)
    {
        var categories = toHashMap(
            layout
                .Channels.Filter(channel => channel.Channel.Type is DiscordChannelType.Category)
                .Map(category => (category.Channel.Id, category))
        );
        var overwrites = categories.Map(category => toHashSet(category.Overwrites));
        var synced = layout
            .Channels.Filter(channel =>
                channel
                    .Channel.Parent.Bind(overwrites.Find)
                    .Exists(parent => parent.Equals(toHashSet(channel.Overwrites)))
            )
            .Fold(HashMap<ChannelId, Seq<ChannelLayout>>(), (groups, channel) =>
            {
                var category = channel.Channel.Parent.IfNone(default(ChannelId));
                return groups.AddOrUpdate(category, groups.Find(category).IfNone([]).Add(channel));
            });
        return new SyncGroups(categories, synced);
    }

    /// <summary>
    ///     Where a change to this channel's overwrites is made: the channel alone, or, for a category or a channel
    ///     synced with one, the category and then every channel synced with it.
    /// </summary>
    [Pure]
    public Seq<ChannelLayout> For(ChannelLayout channel) =>
        channel.Channel.Type is DiscordChannelType.Category
            ? channel.Cons(this.Synced.Find(channel.Channel.Id).IfNone([]))
            : this.CategoryOf(channel).Match(this.For, () => [channel]);

    /// <summary>The channel's category, when the channel is synced with it.</summary>
    [Pure]
    public Option<ChannelLayout> CategoryOf(ChannelLayout channel) =>
        channel
            .Channel.Parent.Filter(parent =>
                this.Synced.Find(parent)
                    .Exists(members =>
                        members.Exists(member => member.Channel.Id == channel.Channel.Id)
                    )
            )
            .Bind(this.Categories.Find);
}
