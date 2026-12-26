// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using Grimoire.Features.Shared.Editors;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;

namespace Grimoire.UnitTests.Features.Shared.Editors;

public sealed class SettingsEditorTelemetryTests
{
    [Fact]
    public async Task A_change_tags_the_picked_count_and_counts_by_editor_and_action()
    {
        var env = new TestEnv();

        await env.Run(Probe(SettingsEditorTelemetry<GrimoireRuntime>.Changed("xp", "never", 3, 1)))
            .ShouldSucceed();

        env.Telemetry.Spans.Last()
            .Tagged.Find(SettingsEditorTelemetry.InteractionPicked)
            .ShouldBe(Some((object)3L));
        env.Telemetry.Counts.ShouldBe([
            (
                Counter.SettingsRuleChanges,
                Tags.Of(
                    (SettingsEditorTelemetry.SettingsEditor, "xp"),
                    (SettingsEditorTelemetry.SettingsEditorAction, "never")
                )
            ),
        ]);
    }

    [Fact]
    public async Task A_choice_that_changed_nothing_is_not_counted()
    {
        var env = new TestEnv();

        await env.Run(Probe(SettingsEditorTelemetry<GrimoireRuntime>.Changed("xp", "never", 3, 0)))
            .ShouldSucceed();

        env.Telemetry.Counts.ShouldBeEmpty();
    }

    private static Eff<GrimoireRuntime, Unit> Probe(Eff<GrimoireRuntime, Unit> effect) =>
        Telemetry<GrimoireRuntime>.Span(Operation.Event("probe", None), effect);
}
