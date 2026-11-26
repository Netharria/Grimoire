// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Mute;
using Grimoire.Settings.Domain;

namespace Grimoire.Features.Moderation.SpamFilter;

/// <summary>
///     The spam filter's wording (spec 3.7, section 5). The mod log embed for a mute is <c>/Mute</c>'s
///     (<see cref="MuteEmbeds.Muted(MuteNotice, DirectMessageOutcome, MuteApplication, LanguageExt.Option{ChannelId})" />,
///     SIN-12). Pure.
/// </summary>
public static class SpamEmbeds
{
    /// <summary>What the muted member is sent (UX 2): the server in bold, and why.</summary>
    [Pure]
    public static DiscordEmbed DirectMessage(MuteNotice notice) =>
        ModerationEmbeds.DirectMessage("Muted",
            $"You have been muted in **{notice.GuildName}** for {notice.Duration} by the spam filter: you sent too "
            + "many messages too quickly.",
            GrimoireColor.Red);

    /// <summary>Spam deleted, but nobody muted (UX 3, KI-107; and the setup problems, whose guild issue says more).</summary>
    [Pure]
    public static string NotMuted(UserId user, ChannelId channel, NotMutedBecause why) =>
        $"{Deleted(user, channel)} Nobody was muted: {Why(why)}";

    /// <summary>
    ///     Spam from a member who's already muted (UX 4, OQ-1): one line for each state, since they mean different
    ///     things. Active: the role is on, but doesn't stop them in that channel. Pending: the role isn't on yet.
    /// </summary>
    [Pure]
    public static string AlreadyMuted(UserId user, ChannelId channel, Settings.Domain.Mute inForce) =>
        inForce.State is ItemState.Pending
            ? $"{Deleted(user, channel)} Their mute until {Timestamp(inForce.EndTime)} isn't in force yet: I couldn't "
              + "give the mute role, and I'm still trying."
            : $"{Deleted(user, channel)} They're already muted until {Timestamp(inForce.EndTime)}, but the mute role "
              + "doesn't stop them posting there. Check the channel's permissions, or run `/Mutes Refresh`.";

    [Pure]
    private static string Deleted(UserId user, ChannelId channel) =>
        $"Deleted spam from {ModerationEmbeds.Mention(user)} in {ChannelExtensions.Mention(channel)}.";

    [Pure]
    private static string Timestamp(DateTimeOffset at) => $"<t:{at.ToUnixTimeSeconds()}:f>";

    [Pure]
    private static string Why(NotMutedBecause why) => why switch
    {
        NotMutedBecause.ModerationOff => "the Moderation module is off.",
        NotMutedBecause.NoMuteRole => "no mute role is set. Use `/Mutes Create` or `/Mutes Set`.",
        NotMutedBecause.MuteRoleMissing => "the mute role no longer exists.",
        NotMutedBecause.CannotGiveRole => "I can't give the mute role.",
        _ => throw new UnreachableException($"Unhandled reason {why}.")
    };
}
