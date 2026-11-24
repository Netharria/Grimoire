// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.Features.Moderation.Ban;


/// <summary>The ban and unban embeds (spec 3.3, section 3.6). Pure.</summary>
public static class BanEmbeds
{
    /// <summary>The reply. The event's log for the same ban is the same embed with the recorded sin.</summary>
    [Pure]
    public static DiscordEmbed Banned(BanRequest request, Option<SinId> sin, DirectMessageOutcome dm) =>
        ModerationEmbeds.Action("Banned", request.Target.Id, sin, request.Call.Acting.Actor,
                request.Reason, dm, GrimoireColor.Red, request.Call.At, ModerationEmbeds.NotRecordedYet)
            .Build();

    /// <summary>What the banned member is sent, before the ban, while the bot can still reach them.</summary>
    [Pure]
    public static DiscordEmbed DirectMessage(BanRequest request) =>
        ModerationEmbeds.DirectMessage("Banned",
            $"You have been banned from **{request.Call.GuildName}**{ModerationEmbeds.ForReason(request.Reason)}",
            GrimoireColor.Red);

    /// <summary>The ban's mod log post, from the event, however the ban was made.</summary>
    [Pure]
    public static DiscordEmbed Logged(UserId user, SinId sin, BanAttribution attribution, DateTimeOffset at) =>
        (attribution switch
        {
            BanAttribution.ByCommand(var pending) => ModerationEmbeds.Action("Banned", user, sin,
                new ModerationActor.Moderator(pending.Claim.Moderator), pending.Claim.Reason, pending.Claim.Dm,
                GrimoireColor.Red, pending.Claim.At),
            BanAttribution.FromAuditLog(var actor, var reason) => ModerationEmbeds.Action("Banned", user, sin, actor,
                reason, None, GrimoireColor.Red, at),
            BanAttribution.Unattributed(var reason) => ModerationEmbeds.Action("Banned", user, sin, None, reason,
                None, GrimoireColor.Red, at),
            // C# 15 can't prove this switch complete without closed (spec 4.1 Part B).
            _ => throw new UnreachableException($"Unhandled ban attribution {attribution}.")
        }).Build();

    /// <summary>The <c>/Unban</c> reply. The event posts the log, with the ban's sin.</summary>
    [Pure]
    public static DiscordEmbed Unbanned(UnbanRequest request) =>
        ModerationEmbeds.Action("Unbanned", request.Target.Id, None, request.Call.Acting.Actor,
                None, None, GrimoireColor.Green, request.Call.At)
            .Build();

    /// <summary>The unban's mod log post (KI-09): the ban's sin, who banned and who unbanned, each when known.</summary>
    [Pure]
    public static DiscordEmbed UnbanLogged(UserId user, LatestBan ban, Option<ModeratorId> unbannedBy,
        DateTimeOffset at)
    {
        var embed = new DiscordEmbedBuilder()
            .WithAuthor("Unbanned")
            .AddField("User", ModerationEmbeds.Mention(user), true)
            .AddField("Sin Id", $"**{ban.Sin}**", true);
        ModerationEmbeds.MentionOf(ban.BannedBy).IfSome(value => embed.AddField("Banned by", value, true));
        unbannedBy.IfSome(value => embed.AddField("Unbanned by", ModerationEmbeds.Mention(value), true));
        return embed.WithColor(GrimoireColor.Green).WithTimestamp(at).Build();
    }
}
