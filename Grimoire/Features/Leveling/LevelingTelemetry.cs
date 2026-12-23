// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.MemberNames;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Telemetry;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Leveling;

public static class LevelingTelemetry<RT>
    where RT : Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>The outcome on the root span, and counted.</summary>
    public static Eff<RT, Unit> Gained(XpOutcome outcome) =>
        from _ in Telemetry<RT>.Tag(
            Tags.Of((LevelingTelemetry.XpOutcomeTag, LevelingTelemetry.Of(outcome)))
        )
        from __ in Telemetry<RT>.Count(
            Counter.XpGains,
            Tags.Of((LevelingTelemetry.XpOutcomeTag, LevelingTelemetry.Of(outcome)))
        )
        select unit;

    /// <summary>Each reward's result counted, and the number granted on the root span when there were any.</summary>
    public static Eff<RT, Unit> Rewarded(Seq<RewardResult> results) =>
        from _ in CountEach(results)
        from __ in Effect.When(
            results.Exists(result => result == RewardResult.Granted),
            Telemetry<RT>.Tag(
                Tags.Of(
                    (
                        LevelingTelemetry.XpRewards,
                        (long)results.Count(result => result == RewardResult.Granted)
                    )
                )
            )
        )
        select unit;

    private static Eff<RT, Unit> CountEach(Seq<RewardResult> results) =>
        results
            .Traverse(result =>
                Telemetry<RT>.Count(
                    Counter.XpRewardResults,
                    Tags.Of((LevelingTelemetry.XpRewardResult, LevelingTelemetry.Of(result)))
                )
            )
            .As()
            .Map(_ => unit);

    /// <summary>The rows and members a committed batch folded.</summary>
    public static Eff<RT, Unit> Compacted(int members, int rows) =>
        from _ in Effect.When(
            rows > 0,
            Telemetry<RT>.Add(
                Counter.XpCompacted,
                rows,
                Tags.Of((LevelingTelemetry.XpCompactedKind, "rows"))
            )
        )
        from __ in Effect.When(
            members > 0,
            Telemetry<RT>.Add(
                Counter.XpCompacted,
                members,
                Tags.Of((LevelingTelemetry.XpCompactedKind, "members"))
            )
        )
        select unit;

    /// <summary>Each leaderboard line counted by which stored names it showed.</summary>
    public static Eff<RT, Unit> Named(Seq<MemberNameKind> kinds) =>
        kinds
            .Traverse(kind =>
                Telemetry<RT>.Count(
                    Counter.LeaderboardNames,
                    Tags.Of((LevelingTelemetry.LeaderboardName, LevelingTelemetry.Of(kind)))
                )
            )
            .As()
            .Map(_ => unit);

    /// <summary>An award or a reclaim, counted, with whether a level was reached on the root span too.</summary>
    public static Eff<RT, Unit> Adjusted(string kind, bool levelUp) =>
        from _ in Telemetry<RT>.Tag(Tags.Of((LevelingTelemetry.XpLevelUp, levelUp)))
        from __ in Telemetry<RT>.Count(
            Counter.XpAdjusted,
            Tags.Of((LevelingTelemetry.XpAdjustment, kind), (LevelingTelemetry.XpLevelUp, levelUp))
        )
        select unit;

    /// <summary>Whether the last batch's totals matched, on the item span.</summary>
    public static Eff<RT, Unit> Checked(bool matched) =>
        Telemetry<RT>.Tag(
            Tags.Of((LevelingTelemetry.XpCompactionCheck, matched ? "matched" : "mismatched"))
        );
}

/// <summary>Leveling's tags. Every value is bounded.</summary>
public static class LevelingTelemetry
{
    public const string XpOutcomeTag = "grimoire.xp.outcome";
    public const string XpRewards = "grimoire.xp.rewards";
    public const string XpRewardResult = "grimoire.xp.reward.result";
    public const string XpCompactedKind = "grimoire.xp.compacted.kind";
    public const string XpCompactionCheck = "grimoire.xp.compaction.check";
    public const string LeaderboardName = "grimoire.xp.leaderboard.name";
    public const string XpAdjustment = "grimoire.xp.adjustment";
    public const string XpLevelUp = "grimoire.xp.level_up";

    [Pure]
    public static string Of(XpOutcome outcome) =>
        outcome switch
        {
            XpOutcome.Excluded => "excluded",
            XpOutcome.Cooling => "cooling",
            XpOutcome.Earned => "earned",
            XpOutcome.LevelUp => "level_up",
            _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null),
        };

    [Pure]
    public static string Of(RewardResult result) =>
        result switch
        {
            RewardResult.Granted => "granted",
            RewardResult.Refused => "refused",
            RewardResult.Missing => "missing",
            RewardResult.Failed => "failed",
            RewardResult.DmFailed => "dm_failed",
            _ => throw new ArgumentOutOfRangeException(nameof(result), result, null),
        };

    [Pure]
    public static string Of(MemberNameKind kind) =>
        kind switch
        {
            MemberNameKind.DisplayAndUsername => "display_and_username",
            MemberNameKind.Display => "display",
            MemberNameKind.Username => "username",
            MemberNameKind.Deleted => "deleted",
            MemberNameKind.Mention => "mention",
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
}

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
    LevelUp,
}

/// <summary>What came of giving one due reward.</summary>
public enum RewardResult
{
    Granted,
    Refused,
    Missing,
    Failed,
    DmFailed,
}
