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
    /// <summary>The reply, and the mod log post. The embed never pings, so the reason is shown verbatim (MOD-68).</summary>
    [Pure]
    public static DiscordEmbed Warned(WarnRequest request, SinId sin, DirectMessageOutcome dm) =>
        new DiscordEmbedBuilder()
            .WithAuthor("Warn")
            .AddField("User", Mention(request.Target.Id), true)
            .AddField("Sin Id", $"**{sin}**", true)
            .AddField("Moderator", Mention(request.Moderator), true)
            .AddField("Reason", request.Reason.Value)
            .AddField("Notified", Notified(dm))
            .WithColor(GrimoireColor.Yellow)
            .WithTimestamp(request.At)
            .Build();

    /// <summary>What the warned member is sent. It names the server, since they may share several with the bot.</summary>
    [Pure]
    public static DiscordEmbed DirectMessage(WarnRequest request, SinId sin) =>
        new DiscordEmbedBuilder()
            .WithAuthor($"Warning Id {sin}")
            .WithDescription(
                $"You have been warned in **{request.GuildName}** by {Mention(request.Moderator)} for {request.Reason}")
            .WithColor(GrimoireColor.Yellow)
            .Build();

    /// <summary>Whether the member was told (Q3b, OQ-2).</summary>
    [Pure]
    public static string Notified(DirectMessageOutcome dm) => dm switch
    {
        DirectMessageOutcome.Sent => "By DM",
        DirectMessageOutcome.NotInServer => "No: they aren't in the server",
        DirectMessageOutcome.Bot => "No: bots can't receive DMs",
        DirectMessageOutcome.Refused => "No: their DMs are closed",
        DirectMessageOutcome.Failed => "No: the DM couldn't be sent",
        // C# 15 can't prove this switch complete without closed (spec 4.1 Part B).
        _ => throw new UnreachableException($"Unhandled DM outcome {dm}.")
    };

    private static string Mention(UserId user) => $"<@{user.Value}>";
    private static string Mention(ModeratorId moderator) => $"<@{moderator.Value}>";
}
