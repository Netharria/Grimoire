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

namespace Grimoire.Features.Shared.Editors;

/// <summary>The settings editors' shared counter.</summary>
public static class SettingsEditorTelemetry<RT>
    where RT : Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>
    ///     How many items were picked, on the span, and the choice counted by editor and action when it changed
    ///     anything.
    /// </summary>
    public static Eff<RT, Unit> Changed(string editor, string action, int picked, int changed) =>
        from _ in Telemetry<RT>.Tag(
            Tags.Of((SettingsEditorTelemetry.InteractionPicked, (long)picked))
        )
        from __ in Effect.When(
            changed > 0,
            Telemetry<RT>.Count(
                Counter.SettingsRuleChanges,
                Tags.Of(
                    (SettingsEditorTelemetry.SettingsEditor, editor),
                    (SettingsEditorTelemetry.SettingsEditorAction, action)
                )
            )
        )
        select unit;
}

public static class SettingsEditorTelemetry
{
    public const string SettingsEditor = "grimoire.settings.editor";
    public const string InteractionPicked = "grimoire.interaction.picked";
    public const string SettingsEditorAction = "grimoire.settings.editor.action";
}
