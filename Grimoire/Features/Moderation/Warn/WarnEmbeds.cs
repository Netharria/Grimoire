// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
namespace Grimoire.Features.Moderation.Warn;

/// <summary>The warn's embeds (spec 3.2, section 3.5). Pure.</summary>
public static class WarnEmbeds
{
    /// <summary>The reply, and the mod log post: the shared action embed (MOD-3), always with a reason (C10).</summary>
    [Pure]
    public static DiscordEmbed Warned(WarnRequest request, SinId sin, DirectMessageOutcome dm) =>
        ModerationEmbeds.Action("Warn", request.Target.Id, sin, request.Call.Acting.Actor,
                request.Reason, dm, GrimoireColor.Yellow, request.Call.At)
            .Build();

    /// <summary>What the warned member is sent. It names the server, since they may share several with the bot.</summary>
    [Pure]
    public static DiscordEmbed DirectMessage(WarnRequest request, SinId sin) =>
        new DiscordEmbedBuilder()
            .WithAuthor($"Warning Id {sin}")
            .WithDescription(
                $"You have been warned in **{request.Call.GuildName}** by {Mention(request.Call.Acting.Moderator)} "
                + $"for {request.Reason}")
            .WithColor(GrimoireColor.Yellow)
            .Build();

    /// <summary>Whether the member was told (Q3b, OQ-2). The wording is shared: <see cref="ModerationEmbeds.Notified" />.</summary>
    [Pure]
    public static string Notified(DirectMessageOutcome dm) => ModerationEmbeds.Notified(dm);

    private static string Mention(ModeratorId moderator) => ModerationEmbeds.Mention(moderator);
}
