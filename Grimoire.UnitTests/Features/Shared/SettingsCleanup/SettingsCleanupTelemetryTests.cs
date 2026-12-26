// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using Grimoire.Features.Shared.SettingsCleanup;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;

namespace Grimoire.UnitTests.Features.Shared.SettingsCleanup;

public sealed class SettingsCleanupTelemetryTests
{
    public static TheoryData<RemovedSetting, string> Settings =>
        new()
        {
            { new RemovedSetting.Log(GuildLogType.MessageDeleted), "log" },
            { new RemovedSetting.UserCommandChannel(), "user_command_channel" },
            { new RemovedSetting.MuteRole(), "mute_role" },
            { new RemovedSetting.Reward(5), "reward" },
            {
                new RemovedSetting.Entry(SettingsCollection.MessageLogOverrides),
                "message_log_override"
            },
            {
                new RemovedSetting.Entry(SettingsCollection.SpamFilterOverrides),
                "spam_filter_override"
            },
            { new RemovedSetting.Entry(SettingsCollection.XpExclusions), "xp_exclusion" },
            {
                new RemovedSetting.Entry(SettingsCollection.DiagnosticsIgnores),
                "diagnostics_ignore"
            },
        };

    public static TheoryData<TargetExistence, string> Answers =>
        new()
        {
            { new TargetExistence.Present(), "present" },
            { new TargetExistence.Deleted(), "deleted" },
            { new TargetExistence.Hidden(), "hidden" },
            { new TargetExistence.OtherGuild(), "other_guild" },
            { new TargetExistence.GuildUnreachable(), "guild_unreachable" },
        };

    [Theory]
    [MemberData(nameof(Settings))]
    public void Each_setting_has_its_tag_value(RemovedSetting setting, string tag) =>
        SettingsCleanupTelemetry.SettingOf(setting).ShouldBe(tag);

    [Theory]
    [InlineData(ScanOutcome.Clean, "clean")]
    [InlineData(ScanOutcome.Removed, "removed")]
    [InlineData(ScanOutcome.GuildGone, "guild_gone")]
    [InlineData(ScanOutcome.GuildUnreachable, "guild_unreachable")]
    [InlineData(ScanOutcome.NotJoined, "not_joined")]
    public void Each_scan_outcome_has_its_tag_value(ScanOutcome outcome, string tag) =>
        SettingsCleanupTelemetry.OutcomeOf(outcome).ShouldBe(tag);

    [Theory]
    [MemberData(nameof(Answers))]
    public void Each_answer_has_its_tag_value(TargetExistence answer, string tag) =>
        SettingsCleanupTelemetry.AnswerOf(answer).ShouldBe(tag);

    [Fact]
    public async Task A_removal_tags_how_many_and_counts_each_by_setting_and_trigger()
    {
        var env = new TestEnv();

        await env.Run(
                Probe(
                    SettingsCleanupTelemetry<GrimoireRuntime>.Removed(
                        [new RemovedSetting.MuteRole(), new RemovedSetting.Reward(5)],
                        CleanupTrigger.Role
                    )
                )
            )
            .ShouldSucceed();

        env.Telemetry.Spans.Last()
            .Tagged.Find(SettingsCleanupTelemetry.SettingsCleanupRemoved)
            .ShouldBe(Some((object)2));
        env.Telemetry.Counts.ShouldBe([
            (Counter.SettingsCleanup, Cleaned("mute_role")),
            (Counter.SettingsCleanup, Cleaned("reward")),
        ]);
    }

    [Fact]
    public async Task A_scan_tags_its_outcome()
    {
        var env = new TestEnv();

        await env.Run(
                Probe(SettingsCleanupTelemetry<GrimoireRuntime>.Scanned(ScanOutcome.NotJoined))
            )
            .ShouldSucceed();

        env.Telemetry.Spans.Last()
            .Tagged.Find(SettingsCleanupTelemetry.SettingsScanOutcome)
            .ShouldBe(Some((object)"not_joined"));
    }

    [Fact]
    public async Task The_lookups_tag_how_many_were_missing_asked_and_deleted()
    {
        var env = new TestEnv();

        await env.Run(
                Probe(
                    SettingsCleanupTelemetry<GrimoireRuntime>.Asked(
                        3,
                        Some(
                            Seq(
                                (
                                    new SettingTarget.Channel(new ChannelId(1)).As(),
                                    new TargetExistence.Deleted().As()
                                ),
                                (
                                    new SettingTarget.Role(new RoleId(2)).As(),
                                    new TargetExistence.Present().As()
                                )
                            )
                        )
                    )
                )
            )
            .ShouldSucceed();

        var tagged = env.Telemetry.Spans.Last().Tagged;
        tagged.Find(SettingsCleanupTelemetry.SettingsScanMissing).ShouldBe(Some((object)3));
        tagged.Find(SettingsCleanupTelemetry.SettingsScanLookups).ShouldBe(Some((object)2));
        tagged.Find(SettingsCleanupTelemetry.SettingsScanDeleted).ShouldBe(Some((object)1));
    }

    [Fact]
    public async Task No_lookups_tag_zero_asked_and_deleted()
    {
        var env = new TestEnv();

        await env.Run(Probe(SettingsCleanupTelemetry<GrimoireRuntime>.Asked(0, None)))
            .ShouldSucceed();

        var tagged = env.Telemetry.Spans.Last().Tagged;
        tagged.Find(SettingsCleanupTelemetry.SettingsScanLookups).ShouldBe(Some((object)0));
        tagged.Find(SettingsCleanupTelemetry.SettingsScanDeleted).ShouldBe(Some((object)0));
    }

    [Theory]
    [InlineData(true, "channel")]
    [InlineData(false, "role")]
    public async Task A_lookup_counts_by_answer_and_target(bool channel, string target)
    {
        var env = new TestEnv();
        var looked = channel
            ? new SettingTarget.Channel(new ChannelId(1)).As()
            : new SettingTarget.Role(new RoleId(1)).As();

        await env.Run(
                SettingsCleanupTelemetry<GrimoireRuntime>.Existence(
                    looked,
                    new TargetExistence.Hidden()
                )
            )
            .ShouldSucceed();

        env.Telemetry.Counts.ShouldBe([
            (
                Counter.SettingsScanExistence,
                Tags.Of(
                    (SettingsCleanupTelemetry.SettingsScanAnswer, "hidden"),
                    (SettingsCleanupTelemetry.SettingsScanTarget, target)
                )
            ),
        ]);
    }

    private static Tags Cleaned(string setting) =>
        Tags.Of(
            (SettingsCleanupTelemetry.SettingsCleanupSetting, setting),
            (SettingsCleanupTelemetry.SettingsCleanupTrigger, "role")
        );

    private static Eff<GrimoireRuntime, Unit> Probe(Eff<GrimoireRuntime, Unit> effect) =>
        Telemetry<GrimoireRuntime>.Span(Operation.Event("probe", None), effect);
}
