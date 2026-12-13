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

namespace Grimoire.Features.Shared.SettingsCleanup;

/// <summary>What was deleted, as the cleanup counter tags it.</summary>
public enum CleanupTrigger
{
    Channel,
    Thread,
    Role
}

/// <summary>The cleanup's tag values. Every value is bounded. Pure.</summary>
public static class SettingsCleanupTelemetry
{
    /// <summary>The setting as the counter tags it.</summary>
    [Pure]
    public static string SettingOf(RemovedSetting removed) => removed switch
    {
        RemovedSetting.Log => "log",
        RemovedSetting.UserCommandChannel => "user_command_channel",
        RemovedSetting.MuteRole => "mute_role",
        RemovedSetting.Reward => "reward",
        RemovedSetting.Entry { Collection: SettingsCollection.MessageLogOverrides } => "message_log_override",
        RemovedSetting.Entry { Collection: SettingsCollection.SpamFilterOverrides } => "spam_filter_override",
        RemovedSetting.Entry { Collection: SettingsCollection.XpExclusions } => "xp_exclusion",
        RemovedSetting.Entry { Collection: SettingsCollection.DiagnosticsIgnores } => "diagnostics_ignore",
        _ => throw new InvariantViolationException($"Unknown removed setting {removed.GetType().Name}.")
    };
}

public static class SettingsCleanupTelemetry<RT> where RT : Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>How many settings went, on the root span, and each one counted by setting and trigger.</summary>
    public static Eff<RT, Unit> Removed(Seq<RemovedSetting> removed, CleanupTrigger trigger) =>
        from _ in Telemetry<RT>.Tag(Tags.Of((TelemetryNames.SettingsCleanupRemoved, removed.Count)))
        from __ in Counted(removed, trigger)
        select unit;

    private static Eff<RT, Unit> Counted(Seq<RemovedSetting> removed, CleanupTrigger trigger) =>
        removed.Fold(Effect.Done<RT>(), (counted, setting) => counted.Bind(_ =>
            Telemetry<RT>.Count(Counter.SettingsCleanup, Tags.Of(
                (TelemetryNames.SettingsCleanupSetting, SettingsCleanupTelemetry.SettingOf(setting)),
                (TelemetryNames.SettingsCleanupTrigger, trigger.ToString().ToLowerInvariant())))));
}
