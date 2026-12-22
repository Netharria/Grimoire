// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Extensions;

public static class DiscordChannelExtensions
{
    public static IEnumerable<KeyValuePair<ChannelId, ChannelId?>> BuildChannelTree(
        this DiscordChannel? channel)
    {
        while (channel is not null)
        {
            yield return new KeyValuePair<ChannelId, ChannelId?>(channel.GetChannelId(), channel.GetParentChannelId());
            channel = channel.Parent;
        }
    }

    extension(DiscordChannel channel)
    {
        [Pure]
        public ChannelId GetChannelId() => new(channel.Id);

        [Pure]
        public ChannelId? GetParentChannelId() =>
            channel.ParentId is not null ? new ChannelId(channel.ParentId.Value) : null;

        public Task<DiscordMessage> GetMessageAsync(MessageId id,
            bool skipCache = false)
            => channel.GetMessageAsync(id.Value, skipCache);
    }
}
