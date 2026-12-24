// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Editors;
using Grimoire.Functional.Capabilities;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Shared.ChannelRules;

public static class ChannelRuleTelemetry<RT>
    where RT : Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>
    ///     How many channels were picked, on the span, and the choice counted when it changed anything.
    /// </summary>
    public static Eff<RT, Unit> Changed(string editor, ChannelRuleChange change, int changed) =>
        SettingsEditorTelemetry<RT>.Changed(
            editor,
            ChannelRuleTelemetry.Of(change),
            change.Picked.Count,
            changed
        );
}

public static class ChannelRuleTelemetry
{
    /// <summary>The action's bounded tag: <c>never</c>, <c>always</c> or <c>clear</c>.</summary>
    [Pure]
    public static string Of(ChannelRuleChange change) =>
        change switch
        {
            ChannelRuleChange.Set { Option: ChannelRule.Never } => ChannelRuleIds.Never,
            ChannelRuleChange.Set => ChannelRuleIds.Always,
            ChannelRuleChange.Clear => ChannelRuleIds.Clear,
        };
}
