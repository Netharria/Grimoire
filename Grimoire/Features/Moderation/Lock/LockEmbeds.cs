// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain;
using LanguageExt;

namespace Grimoire.Features.Moderation.Lock;


/// <summary>The lock's embeds and log lines (spec 3.5, section 3.8). Pure.</summary>
public static class LockEmbeds
{
    /// <summary>The reply, and the mod log post (UX 1): Channel, Moderator and Length, then Reason, and Status when not on.</summary>
    [Pure]
    public static DiscordEmbed Locked(LockRequest request, LockTarget target, LockApplication application)
    {
        var embed = new DiscordEmbedBuilder()
            .WithAuthor("Lock")
            .AddField("Channel", Mention(target.Snapshot.Id), true)
            .AddField("Moderator", ModerationEmbeds.Mention(request.Call.Acting.Moderator), true)
            .AddField("Length", request.Duration.ToString(), true)
            .WithColor(GrimoireColor.Purple)
            .WithTimestamp(request.Call.At);
        request.Reason.IfSome(reason => embed.AddField("Reason", reason.Value));
        LockWording.Status(application).IfSome(status => embed.AddField("Status", status));
        return embed.Build();
    }

    /// <summary>The <c>/Unlock</c> reply and log (UX 1, UX 4).</summary>
    [Pure]
    public static DiscordEmbed Unlocked(ChannelId channel, ModeratorId moderator, Option<ModerationReason> reason,
        DateTimeOffset at)
    {
        var embed = new DiscordEmbedBuilder()
            .WithAuthor("Unlock")
            .AddField("Channel", Mention(channel), true)
            .AddField("Moderator", ModerationEmbeds.Mention(moderator), true)
            .WithColor(GrimoireColor.Purple)
            .WithTimestamp(at);
        reason.IfSome(value => embed.AddField("Reason", value.Value));
        return embed.Build();
    }

    /// <summary>The expiry's announcement in the channel and its log line (today's text).</summary>
    [Pure]
    public static string ExpiredLog(ChannelId channel) => $"Lock on {Mention(channel)} has expired.";

    /// <summary>A queued lock that's now in force (UX 3).</summary>
    [Pure]
    public static string NowInForceLog(ChannelId channel) => $"Lock on {Mention(channel)} is now in force.";

    /// <summary>A Pending lock that ran out before it could be applied (UX 3).</summary>
    [Pure]
    public static string EndedUnappliedLog(ChannelId channel) =>
        $"Lock on {Mention(channel)} ended before it could be applied.";

    /// <summary>An expiry that gave up (TD-4, OQ-7): the channel may still be locked.</summary>
    [Pure]
    public static string GaveUpLog(ChannelId channel, ItemFailure failure) =>
        $"Lock on {Mention(channel)} ended, but I couldn't restore its permissions: {GaveUpWhy(failure)}. "
        + $"Run `/Unlock` on it once I have **Manage Roles** there.";

    [Pure]
    public static string Mention(ChannelId channel) => $"<#{channel.Value}>";

    [Pure]
    private static string GaveUpWhy(ItemFailure failure) => failure switch
    {
        ItemFailure.Refused => "I'm not allowed to (Manage Roles in that channel)",
        ItemFailure.Defect => "something went wrong",
        ItemFailure.TargetGone => "the channel no longer exists",
        ItemFailure.RoleGone => "something went wrong",
        _ => throw new UnreachableException($"Unhandled failure {failure}.")
    };
}
