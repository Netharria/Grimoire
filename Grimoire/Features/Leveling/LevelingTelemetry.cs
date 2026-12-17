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

namespace Grimoire.Features.Leveling;

/// <summary>What the XP step did with a message.</summary>
public enum XpOutcome
{
    /// <summary>The channel, the member or one of their roles is left out of XP.</summary>
    Excluded,

    /// <summary>The member's cooldown, in memory or stored, hasn't ended.</summary>
    Cooling,

    /// <summary>XP was earned without a new level.</summary>
    Earned,

    /// <summary>XP was earned and a new level reached.</summary>
    LevelUp
}

/// <summary>What came of giving one due reward.</summary>
public enum RewardResult
{
    Granted,
    Refused,
    Missing,
    Failed,
    DmFailed
}

/// <summary>Leveling's tags. Every value is bounded.</summary>
public static class LevelingTelemetry
{
    [Pure]
    public static string Of(XpOutcome outcome) => outcome switch
    {
        XpOutcome.Excluded => "excluded",
        XpOutcome.Cooling => "cooling",
        XpOutcome.Earned => "earned",
        XpOutcome.LevelUp => "level_up",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null)
    };

    [Pure]
    public static string Of(RewardResult result) => result switch
    {
        RewardResult.Granted => "granted",
        RewardResult.Refused => "refused",
        RewardResult.Missing => "missing",
        RewardResult.Failed => "failed",
        RewardResult.DmFailed => "dm_failed",
        _ => throw new ArgumentOutOfRangeException(nameof(result), result, null)
    };
}

public static class LevelingTelemetry<RT> where RT : Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>The outcome on the root span, and counted.</summary>
    public static Eff<RT, Unit> Gained(XpOutcome outcome) =>
        from _ in Telemetry<RT>.Tag(Tags.Of((TelemetryNames.XpOutcome, LevelingTelemetry.Of(outcome))))
        from __ in Telemetry<RT>.Count(Counter.XpGains,
            Tags.Of((TelemetryNames.XpOutcome, LevelingTelemetry.Of(outcome))))
        select unit;

    /// <summary>Each reward's result counted, and the number granted on the root span when there were any.</summary>
    public static Eff<RT, Unit> Rewarded(Seq<RewardResult> results) =>
        from _ in CountEach(results)
        from __ in Effect.When(results.Exists(result => result == RewardResult.Granted),
            Telemetry<RT>.Tag(Tags.Of((TelemetryNames.XpRewards,
                (long)results.Count(result => result == RewardResult.Granted)))))
        select unit;

    private static Eff<RT, Unit> CountEach(Seq<RewardResult> results) =>
        results.Traverse(result => Telemetry<RT>.Count(Counter.XpRewardResults,
            Tags.Of((TelemetryNames.XpRewardResult, LevelingTelemetry.Of(result))))).As().Map(_ => unit);

    /// <summary>The rows and members a committed batch folded.</summary>
    public static Eff<RT, Unit> Compacted(int members, int rows) =>
        from _ in Effect.When(rows > 0, Telemetry<RT>.Add(Counter.XpCompacted, rows,
            Tags.Of((TelemetryNames.XpCompactedKind, "rows"))))
        from __ in Effect.When(members > 0, Telemetry<RT>.Add(Counter.XpCompacted, members,
            Tags.Of((TelemetryNames.XpCompactedKind, "members"))))
        select unit;

    /// <summary>Whether the last batch's totals matched, on the item span.</summary>
    public static Eff<RT, Unit> Checked(bool matched) =>
        Telemetry<RT>.Tag(Tags.Of((TelemetryNames.XpCompactionCheck, matched ? "matched" : "mismatched")));
}
