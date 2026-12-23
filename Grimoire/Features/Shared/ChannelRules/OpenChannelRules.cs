// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Shared.ChannelRules;

/// <summary>The channel rules editor drawn from the setting's document and the server's layout, both read from caches.</summary>
public static class OpenChannelRules<RT>
    where RT : Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>
{
    /// <summary>A slash command's opening: the editor on its first page.</summary>
    public static Eff<RT, Opening> Run<TDoc>(ChannelRuleSet<TDoc> set, ModeratorCall call)
        where TDoc : class, IChannelRuleDocument<TDoc> =>
        View(set, call, 0, string.Empty).Map(Opening (view) => new Opening.Message(view));

    /// <summary>The editor on <paramref name="page" />, with <paramref name="status" /> under the rules.</summary>
    public static Eff<RT, DiscordInteractionResponseBuilder> View<TDoc>(
        ChannelRuleSet<TDoc> set,
        ModeratorCall call,
        int page,
        string status
    )
        where TDoc : class, IChannelRuleDocument<TDoc> =>
        from document in Settings<RT>.Read<TDoc>(call.Guild)
        from layout in Discord<RT>.GetLayout(call.Guild)
        select ChannelRulesView.Of(
            set,
            ChannelRuleTree.Of(document.Channels, layout),
            page,
            status,
            call.At
        );
}
