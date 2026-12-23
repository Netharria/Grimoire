// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using LanguageExt;

namespace Grimoire.Features.Moderation.Sins;

/// <summary>
///     The sin commands' replies, log posts and /SinLog pages. Pure. /Pardon, /Reason and /Forget use one embed for the
///     reply and the log.
/// </summary>
public static class SinEmbeds
{
    /// <summary>A first pardon, or a reason added to an existing one.</summary>
    [Pure]
    public static DiscordEmbed Pardoned(
        FoundSin found,
        ModeratorCall call,
        ModerationReason reason,
        bool first
    ) =>
        first
            ? Action("Pardoned", found, call, reason).Build()
            : WithPrevious(
                    Action("Pardon reason updated", found, call, reason),
                    found.Sin.Pardon.Bind(p => p.Reason)
                )
                .Build();

    public static DiscordEmbedBuilder Action(
        string title,
        FoundSin found,
        ModeratorCall call,
        ModerationReason reason
    ) =>
        ModerationEmbeds.Action(
            title,
            found.Sin.User,
            found.Sin.Id,
            Some<ModerationActor>(call.Acting.Actor),
            Some(reason),
            None,
            GrimoireColor.Green,
            call.At
        );

    public static DiscordEmbedBuilder WithPrevious(
        DiscordEmbedBuilder embed,
        Option<ModerationReason> previous
    ) => embed.AddField("Previous reason", ModerationEmbeds.ReasonText(previous));

    /// <summary>"Warns", "Mutes", "Bans", "Kicks".</summary>
    public static string Plural(SinType type) => $"{type}s";
}
