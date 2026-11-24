// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Features.Moderation.Kick;


/// <summary>The kick's embeds (spec 3.3, section 3.6). Pure.</summary>
public static class KickEmbeds
{
    /// <summary>The reply, and the mod log post.</summary>
    [Pure]
    public static DiscordEmbed Kicked(KickRequest request, SinId sin, DirectMessageOutcome dm) =>
        ModerationEmbeds.Action("Kick", request.Target.User.Id, sin, request.Call.Acting.Actor,
                request.Reason, dm, GrimoireColor.Yellow, request.Call.At)
            .Build();

    /// <summary>What the kicked member is sent, before the kick.</summary>
    [Pure]
    public static DiscordEmbed DirectMessage(KickRequest request) =>
        ModerationEmbeds.DirectMessage("Kicked",
            $"You have been kicked from **{request.Call.GuildName}**{ModerationEmbeds.ForReason(request.Reason)}",
            GrimoireColor.Yellow);
}
