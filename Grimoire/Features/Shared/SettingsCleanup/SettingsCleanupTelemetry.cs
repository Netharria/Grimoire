// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Telemetry;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Shared.SettingsCleanup;

public static class SettingsCleanupTelemetry<RT>
    where RT : Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>How many settings went, on the root span, and each one counted by setting and trigger.</summary>
    public static Eff<RT, Unit> Removed(Seq<RemovedSetting> removed, CleanupTrigger trigger) =>
        from _ in Telemetry<RT>.Tag(
            Tags.Of((SettingsCleanupTelemetry.SettingsCleanupRemoved, removed.Count))
        )
        from __ in Counted(removed, trigger)
        select unit;

    private static Eff<RT, Unit> Counted(Seq<RemovedSetting> removed, CleanupTrigger trigger) =>
        removed.Fold(Effect.Done<RT>(), (counted, setting) =>
            counted.Bind(_ =>
                Telemetry<RT>.Count(
                    Counter.SettingsCleanup,
                    Tags.Of(
                        (
                            SettingsCleanupTelemetry.SettingsCleanupSetting,
                            SettingsCleanupTelemetry.SettingOf(setting)
                        ),
                        (
                            SettingsCleanupTelemetry.SettingsCleanupTrigger,
                            trigger.ToString().ToLowerInvariant()
                        )
                    )
                )
            )
        );

    /// <summary>How a guild's scan ended, on its item span.</summary>
    public static Eff<RT, Unit> Scanned(ScanOutcome outcome) =>
        Telemetry<RT>.Tag(
            Tags.Of(
                (
                    SettingsCleanupTelemetry.SettingsScanOutcome,
                    SettingsCleanupTelemetry.OutcomeOf(outcome)
                )
            )
        );

    /// <summary>How many targets were missing from the layout, how many were looked up and how many were deleted.</summary>
    public static Eff<RT, Unit> Asked(
        int missing,
        Option<Seq<(SettingTarget Target, TargetExistence Answer)>> answers
    ) =>
        Telemetry<RT>.Tag(
            Tags.Of(
                (SettingsCleanupTelemetry.SettingsScanMissing, missing),
                (
                    SettingsCleanupTelemetry.SettingsScanLookups,
                    answers.Map(found => found.Count).IfNone(0)
                ),
                (
                    SettingsCleanupTelemetry.SettingsScanDeleted,
                    answers
                        .Map(found =>
                            found.Count(answer => answer.Answer is TargetExistence.Deleted)
                        )
                        .IfNone(0)
                )
            )
        );

    /// <summary>One lookup's answer, counted by the answer and the kind of target.</summary>
    public static Eff<RT, Unit> Existence(SettingTarget target, TargetExistence answer) =>
        Telemetry<RT>.Count(
            Counter.SettingsScanExistence,
            Tags.Of(
                (
                    SettingsCleanupTelemetry.SettingsScanAnswer,
                    SettingsCleanupTelemetry.AnswerOf(answer)
                ),
                (
                    SettingsCleanupTelemetry.SettingsScanTarget,
                    target is SettingTarget.Channel ? "channel" : "role"
                )
            )
        );
}

/// <summary>The cleanup's tag values. Every value is bounded. Pure.</summary>
public static class SettingsCleanupTelemetry
{
    public const string SettingsCleanupRemoved = "grimoire.settings.cleanup.removed";
    public const string SettingsCleanupSetting = "grimoire.settings.cleanup.setting";
    public const string SettingsCleanupTrigger = "grimoire.settings.cleanup.trigger";
    public const string SettingsScanOutcome = "grimoire.settings.scan.outcome";
    public const string SettingsScanMissing = "grimoire.settings.scan.missing";
    public const string SettingsScanLookups = "grimoire.settings.scan.lookups";
    public const string SettingsScanDeleted = "grimoire.settings.scan.deleted";
    public const string SettingsScanAnswer = "grimoire.settings.scan.answer";
    public const string SettingsScanTarget = "grimoire.settings.scan.target";

    /// <summary>The setting as the counter tags it.</summary>
    [Pure]
    public static string SettingOf(RemovedSetting removed) =>
        removed switch
        {
            RemovedSetting.Log => "log",
            RemovedSetting.UserCommandChannel => "user_command_channel",
            RemovedSetting.MuteRole => "mute_role",
            RemovedSetting.Reward => "reward",
            RemovedSetting.Entry { Collection: SettingsCollection.MessageLogOverrides } =>
                "message_log_override",
            RemovedSetting.Entry { Collection: SettingsCollection.SpamFilterOverrides } =>
                "spam_filter_override",
            RemovedSetting.Entry { Collection: SettingsCollection.XpExclusions } => "xp_exclusion",
            RemovedSetting.Entry { Collection: SettingsCollection.DiagnosticsIgnores } =>
                "diagnostics_ignore",
            _ => throw new InvariantViolationException(
                $"Unknown removed setting {removed.GetType().Name}."
            ),
        };

    /// <summary>A scan's outcome as the span tags it.</summary>
    [Pure]
    public static string OutcomeOf(ScanOutcome outcome) =>
        outcome switch
        {
            ScanOutcome.Clean => "clean",
            ScanOutcome.Removed => "removed",
            ScanOutcome.GuildGone => "guild_gone",
            ScanOutcome.GuildUnreachable => "guild_unreachable",
            ScanOutcome.NotJoined => "not_joined",
            _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null),
        };

    /// <summary>A lookup's answer as the counter tags it.</summary>
    [Pure]
    public static string AnswerOf(TargetExistence answer) =>
        answer switch
        {
            TargetExistence.Present => "present",
            TargetExistence.Deleted => "deleted",
            TargetExistence.Hidden => "hidden",
            TargetExistence.OtherGuild => "other_guild",
            TargetExistence.GuildUnreachable => "guild_unreachable",
        };
}

/// <summary>What was deleted, as the cleanup counter tags it.</summary>
public enum CleanupTrigger
{
    Channel,
    Thread,
    Role,
    Scan,
}
