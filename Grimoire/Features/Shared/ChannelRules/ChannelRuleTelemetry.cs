// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Telemetry;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Shared.ChannelRules;

public static class ChannelRuleTelemetry
{
    /// <summary>The action's bounded tag: <c>never</c>, <c>always</c> or <c>clear</c>.</summary>
    [Pure]
    public static string Of(ChannelRuleChange change) => change switch
    {
        ChannelRuleChange.Set { Option: RuleOption.Never } => ChannelRuleIds.Never,
        ChannelRuleChange.Set => ChannelRuleIds.Always,
        ChannelRuleChange.Clear => ChannelRuleIds.Clear,
        _ => throw new InvariantViolationException($"Unknown change {change.GetType().Name}.")
    };
}

public static class ChannelRuleTelemetry<RT> where RT : Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>
    ///     How many channels were picked, on the span, and the choice counted when it changed anything.
    /// </summary>
    public static Eff<RT, Unit> Changed(string editor, ChannelRuleChange change, int changed) =>
        SettingsEditorTelemetry<RT>.Changed(editor, ChannelRuleTelemetry.Of(change), change.Picked.Count, changed);
}

public static class SettingsEditorTelemetry<RT> where RT : Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>
    ///     How many items were picked, on the span, and the choice counted by editor and action when it changed
    ///     anything.
    /// </summary>
    public static Eff<RT, Unit> Changed(string editor, string action, int picked, int changed) =>
        from _ in Telemetry<RT>.Tag(Tags.Of((TelemetryNames.InteractionPicked, (long)picked)))
        from __ in Effect.When(changed > 0, Telemetry<RT>.Count(Counter.SettingsRuleChanges, Tags.Of(
            (TelemetryNames.SettingsEditor, editor),
            (TelemetryNames.SettingsEditorAction, action))))
        select unit;
}
