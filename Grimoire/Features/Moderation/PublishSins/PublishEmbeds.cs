// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Sins;

namespace Grimoire.Features.Moderation.PublishSins;

public static class PublishEmbeds
{
    /// <summary>
    ///     The public entry. A ban or kick shows the sin's date and newest reason; an unban the pardon's date and
    ///     newest reason (Q8b). The user is shown by name and id: a mention of someone who left shows nothing useful.
    /// </summary>
    [Pure]
    public static DiscordEmbed Public(FoundSin found, PublishType what)
    {
        var (at, reason) = what is PublishType.Unban
            ? found.Sin.Pardon.Match(pardon => (pardon.At, pardon.Reason), () => (found.Sin.At, found.Sin.Reason))
            : (found.Sin.At, found.Sin.Reason);
        return new DiscordEmbedBuilder()
            .WithTitle(what.ToString())
            .WithDescription($"**Date:** {Formatter.Timestamp(at, TimestampFormat.ShortDateTime)}\n"
                             + $"**User:** {found.ShownName} ({found.Sin.User})\n"
                             + $"**Reason:** {SinEmbeds.ReasonText(reason)}")
            .WithColor(GrimoireColor.Purple)
            .Build();
    }
}
