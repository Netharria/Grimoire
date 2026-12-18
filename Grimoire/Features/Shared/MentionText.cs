// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Features.Shared;

/// <summary>Discord mentions built from ids, for replies, logs and embeds. Pure.</summary>
public static class MentionText
{
    [Pure]
    public static string Of(UserId user) => $"<@{user.Value}>";

    [Pure]
    public static string Of(ModeratorId moderator) => $"<@{moderator.Value}>";

    [Pure]
    public static string Of(ChannelId channel) => $"<#{channel.Value}>";
}
