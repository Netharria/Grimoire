// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Sins;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Moderation.SpamFilter;

/// <summary>
///     <c>/SpamFilter View</c> (spec 3.7, section 2.4): the cached document, each channel looked up so a deleted one
///     is left out (SPAM-63), and the lines as pages (SPAM-64). A failed read is the generic error (spec 2.5, OQ-4).
/// </summary>
public static class ViewSpamFilterOverrides<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(ModeratorCall call) =>
        from overrides in Settings<RT>.Read<SpamFilterOverrides>(call.Guild)
        from present in Present(overrides)
        select ViewSpamFilterOverrides.Render(present);

    /// <summary>The overrides whose channel still exists, in the document's order.</summary>
    private static Eff<RT, Seq<(ChannelId Channel, SpamFilterOverrideOption Option)>> Present(
        SpamFilterOverrides overrides) =>
        overrides.Channels.ToSeq()
            .Traverse(entry => Present(entry.Key, entry.Value))
            .As()
            .Map(found => found.Somes());

    /// <summary>The channel's line, or None when it's been deleted. Any other failure fails the command.</summary>
    private static Eff<RT, Option<(ChannelId, SpamFilterOverrideOption)>> Present(ChannelId channel,
        SpamFilterOverrideOption option) =>
        Effect.OrNone(Discord<RT>.GetChannel(channel)).Map(found => found.Map(_ => (channel, option)));
}

/// <summary>The view's rendering. Pure.</summary>
public static class ViewSpamFilterOverrides
{
    public const string Title = "Spam Filter Override Settings";

    [Pure]
    public static Reply Render(Seq<(ChannelId Channel, SpamFilterOverrideOption Option)> overrides) =>
        Reply.Pages(GrimoireColor.Purple, Title,
            overrides.IsEmpty ? ["None"] : SinEmbeds.Pages(overrides.Map(Line)));

    /// <summary>Today's line (SPAM-60).</summary>
    [Pure]
    public static string Line((ChannelId Channel, SpamFilterOverrideOption Option) entry) =>
        ChannelExtensions.Mention(entry.Channel)
        + (entry.Option is SpamFilterOverrideOption.AlwaysFilter ? " - Always Filter" : " - Never Filter") + "\n";
}
