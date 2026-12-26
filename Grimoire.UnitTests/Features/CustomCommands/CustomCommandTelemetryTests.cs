// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using Grimoire.Features.CustomCommands;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;

namespace Grimoire.UnitTests.Features.CustomCommands;

public sealed class CustomCommandTelemetryTests
{
    [Theory]
    [InlineData(CommandUse.Ran, "ran")]
    [InlineData(CommandUse.Unknown, "unknown")]
    [InlineData(CommandUse.NotAllowed, "not_allowed")]
    [InlineData(CommandUse.Empty, "empty")]
    [InlineData(CommandUse.Refused, "refused")]
    public void Each_use_has_its_tag_value(CommandUse use, string tag) =>
        CustomCommandTelemetry.Of(use).ShouldBe(tag);

    [Theory]
    [InlineData(CommandSave.Added, "added")]
    [InlineData(CommandSave.Updated, "updated")]
    [InlineData(CommandSave.Changed, "changed")]
    [InlineData(CommandSave.Forced, "forced")]
    [InlineData(CommandSave.Restored, "restored")]
    public void Each_save_has_its_tag_value(CommandSave save, string tag) =>
        CustomCommandTelemetry.Of(save).ShouldBe(tag);

    [Theory]
    [InlineData(CommandTrigger.Text, "text")]
    [InlineData(CommandTrigger.Slash, "slash")]
    public void Each_trigger_has_its_tag_value(CommandTrigger trigger, string tag) =>
        CustomCommandTelemetry.Of(trigger).ShouldBe(tag);

    [Fact]
    public async Task A_text_use_tags_the_message_and_counts_by_trigger_and_outcome()
    {
        var env = new TestEnv();

        await env.Run(
                Probe(
                    CustomCommandTelemetry<GrimoireRuntime>.Used(
                        CommandTrigger.Text,
                        CommandUse.Ran
                    )
                )
            )
            .ShouldSucceed();

        env.Telemetry.Spans.Last()
            .Tagged.Find(CustomCommandTelemetry.MessageCommand)
            .ShouldBe(Some((object)"ran"));
        env.Telemetry.Counts.ShouldBe([
            (
                Counter.CustomCommandUses,
                Tags.Of(
                    (CustomCommandTelemetry.CustomCommandTrigger, "text"),
                    (CustomCommandTelemetry.CustomCommandOutcome, "ran")
                )
            ),
        ]);
    }

    [Fact]
    public async Task A_slash_use_leaves_the_message_tag_off()
    {
        var env = new TestEnv();

        await env.Run(
                Probe(
                    CustomCommandTelemetry<GrimoireRuntime>.Used(
                        CommandTrigger.Slash,
                        CommandUse.Unknown
                    )
                )
            )
            .ShouldSucceed();

        env.Telemetry.Spans.Last()
            .Tagged.Find(CustomCommandTelemetry.MessageCommand)
            .IsNone.ShouldBeTrue();
        env.Telemetry.Counts.ShouldHaveSingleItem().Counter.ShouldBe(Counter.CustomCommandUses);
    }

    [Fact]
    public async Task A_save_counts_by_how_it_was_saved()
    {
        var env = new TestEnv();

        await env.Run(CustomCommandTelemetry<GrimoireRuntime>.Saved(CommandSave.Forced))
            .ShouldSucceed();

        env.Telemetry.Counts.ShouldBe([
            (
                Counter.CustomCommandSaves,
                Tags.Of((CustomCommandTelemetry.CustomCommandSave, "forced"))
            ),
        ]);
    }

    private static Eff<GrimoireRuntime, Unit> Probe(Eff<GrimoireRuntime, Unit> effect) =>
        Telemetry<GrimoireRuntime>.Span(Operation.Event("probe", None), effect);
}
