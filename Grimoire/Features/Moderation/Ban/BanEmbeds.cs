// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.Features.Moderation.Ban;

/// <summary>The ban and unban embeds. Pure.</summary>
public static class BanEmbeds
{
    /// <summary>The reply. The event's log for the same ban is the same embed with the recorded sin.</summary>
    [Pure]
    public static DiscordEmbed Banned(
        BanRequest request,
        Option<SinId> sin,
        DirectMessageOutcome dm
    ) =>
        ModerationEmbeds
            .Action(
                "Banned",
                request.Target.Id,
                sin,
                request.Call.Acting.Actor,
                request.Reason,
                dm,
                GrimoireColor.Red,
                request.Call.At,
                BanEmbeds.NotRecordedYet
            )
            .Build();

    /// <summary>The <c>/Unban</c> reply. The event posts the log, with the ban's sin.</summary>
    [Pure]
    public static DiscordEmbed Unbanned(UnbanRequest request) =>
        ModerationEmbeds
            .Action(
                "Unbanned",
                request.Target.Id,
                None,
                request.Call.Acting.Actor,
                None,
                None,
                GrimoireColor.Green,
                request.Call.At
            )
            .Build();

    /// <summary>What the reply shows for a ban whose event hasn't recorded it yet.</summary>
    public const string NotRecordedYet = "Not recorded yet: it will appear in the mod log.";
}
