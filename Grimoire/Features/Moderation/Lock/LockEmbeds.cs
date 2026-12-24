// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Features.Moderation.Lock;

/// <summary>The lock's embeds and log lines. Pure.</summary>
public static class LockEmbeds
{
    [Pure]
    public static string Mention(ChannelId channel) => $"<#{channel.Value}>";
}
