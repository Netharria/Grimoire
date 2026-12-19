// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.ChannelRules;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Services;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Leveling.Ignores;

/// <summary><c>/Ignore View</c>: the channel rules as the editor's tree, then the ignored roles and users.</summary>
public static class ViewIgnores<RT>
    where RT : Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ITimeIO>
{
    public static Eff<RT, Reply> Run(ModeratorCall call) =>
        from exclusions in Settings<RT>.Read<XpExclusions>(call.Guild)
        from layout in Discord<RT>.GetLayout(call.Guild)
        let rules = ChannelRuleTree.Of(XpIgnoreEditors.Channels.Rules(exclusions), layout)
        select LevelingEmbeds.Ignores(exclusions,
            rules.Lines.Map(line => ChannelRulesView.Line(line, XpIgnoreEditors.Channels.Words)));
}
