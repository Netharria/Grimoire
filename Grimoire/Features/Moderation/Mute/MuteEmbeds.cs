// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain;
using LanguageExt;

namespace Grimoire.Features.Moderation.Mute;
/// <summary>The mute's embeds (spec 3.4, section 3.7). Pure.</summary>
public static class MuteEmbeds
{
    /// <summary>
    ///     The reply, and the mod log post: User, Sin Id and Moderator on the first row, Length and Notified on the
    ///     second (owner, 2026-11-21), then the Reason, and a Status only when the role isn't on yet (UX 2).
    /// </summary>
    [Pure]
    public static DiscordEmbed Muted(MuteRequest request, SinId sin, DirectMessageOutcome dm,
        MuteApplication application)
    {
        var embed = ModerationEmbeds.Action("Mute", request.Target.Id, sin,
                request.Call.Acting.Actor, None, None, GrimoireColor.Red, request.Call.At)
            .AddField("Length", request.Duration.ToString(), true)
            .AddField("Notified", ModerationEmbeds.Notified(dm), true);
        request.Reason.IfSome(reason => embed.AddField("Reason", reason.Value));
        MuteRoles.Status(application).IfSome(status => embed.AddField("Status", status));
        return embed.Build();
    }

    /// <summary>What the muted member is sent (UX 4: the server in bold).</summary>
    [Pure]
    public static DiscordEmbed DirectMessage(MuteRequest request) =>
        ModerationEmbeds.DirectMessage("Muted",
            $"You have been muted in **{request.Call.GuildName}** for {request.Duration} by "
            + $"{ModerationEmbeds.Mention(request.Call.Acting.Moderator)}{ModerationEmbeds.ForReason(request.Reason)}",
            GrimoireColor.Red);

    /// <summary>What the member is sent when the mute ends (UX 4).</summary>
    [Pure]
    public static DiscordEmbed Ended(string guildName) =>
        ModerationEmbeds.DirectMessage("Mute ended", $"Your mute in **{guildName}** has ended.", GrimoireColor.Green);

    /// <summary>The mod log's line for an expiry (today's text).</summary>
    [Pure]
    public static string ExpiredLog(UserId user) => $"Mute on {ModerationEmbeds.Mention(user)} has expired.";

    /// <summary>A queued or waiting mute that's now in force (UX 5).</summary>
    [Pure]
    public static string NowInForceLog(UserId user) => $"Mute on {ModerationEmbeds.Mention(user)} is now in force.";

    /// <summary>A Pending mute that ran out before it could be applied (UX 5).</summary>
    [Pure]
    public static string EndedUnappliedLog(UserId user) =>
        $"Mute on {ModerationEmbeds.Mention(user)} ended before it could be applied.";

    /// <summary>An expiry that gave up (TD-4): the role may still be on the member.</summary>
    [Pure]
    public static string GaveUpLog(UserId user, ItemFailure failure) =>
        $"Mute on {ModerationEmbeds.Mention(user)} ended, but I couldn't take the mute role off: "
        + $"{GaveUpWhy(failure)}. Remove it by hand.";

    /// <summary>A member who rejoined during their mute (UX 5).</summary>
    [Pure]
    public static string RejoinedLog(UserId user) =>
        $"{ModerationEmbeds.Mention(user)} rejoined while muted; the mute role is back on.";

    /// <summary>The startup check's restore (spec 3.4, section 2.5).</summary>
    [Pure]
    public static string RestoredLog(UserId user) =>
        $"{ModerationEmbeds.Mention(user)} rejoined while I was offline; the mute role is back on.";

    [Pure]
    private static string GaveUpWhy(ItemFailure failure) => failure switch
    {
        ItemFailure.Refused => "I'm not allowed to (Manage Roles, or the role order)",
        ItemFailure.Defect => "something went wrong",
        ItemFailure.TargetGone => "they weren't in the server",
        ItemFailure.RoleGone => "the mute role no longer exists",
        _ => throw new UnreachableException($"Unhandled failure {failure}.")
    };
}

/// <summary>The unmute's embeds (spec 3.4, section 3.7). Pure.</summary>
public static class UnmuteEmbeds
{
    /// <summary>The reply and the log: green, or yellow with the explanation when no role was left (MOD-118).</summary>
    [Pure]
    public static DiscordEmbed Unmuted(UnmuteRequest request, DirectMessageOutcome dm, Option<string> explanation)
    {
        var embed = ModerationEmbeds.Action("Unmute", request.Target.Id, None,
            request.Call.Acting.Actor, None, dm,
            explanation.IsSome ? GrimoireColor.Yellow : GrimoireColor.Green, request.Call.At);
        explanation.IfSome(text => embed.WithDescription(text));
        return embed.Build();
    }

    [Pure]
    public static DiscordEmbed DirectMessage(UnmuteRequest request) =>
        ModerationEmbeds.DirectMessage("Unmuted",
            $"You have been unmuted in **{request.Call.GuildName}** by "
            + ModerationEmbeds.Mention(request.Call.Acting.Moderator),
            GrimoireColor.Green);
}
