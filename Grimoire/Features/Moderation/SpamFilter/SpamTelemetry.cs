// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Mute;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Telemetry;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Moderation.SpamFilter;

/// <summary>The spam filter's tags (spec 3.7, section 7). Every value is bounded.</summary>
public static class SpamTelemetry
{
    [Pure]
    public static string Of(SpamVerdict verdict) => verdict is SpamVerdict.Spam ? "spam" : "clean";

    [Pure]
    public static string Of(SpamOutcome outcome) => outcome switch
    {
        SpamOutcome.Muted { Application: MuteApplication.Applied } => "muted",
        SpamOutcome.Muted => "queued",
        SpamOutcome.AlreadyMuted => "already_muted",
        SpamOutcome.NotMuted(NotMutedBecause.ModerationOff) => "moderation_off",
        SpamOutcome.NotMuted(NotMutedBecause.NoMuteRole) => "no_mute_role",
        SpamOutcome.NotMuted(NotMutedBecause.MuteRoleMissing) => "mute_role_missing",
        SpamOutcome.NotMuted(NotMutedBecause.CannotGiveRole) => "cannot_give_role",
        _ => throw new UnreachableException($"Unhandled spam outcome {outcome}.")
    };
}

public static class SpamTelemetry<RT> where RT : Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>The verdict on the root span, and the points for a spam one (a span tag, never a metric tag).</summary>
    public static Eff<RT, Unit> Scored(SpamVerdict verdict) =>
        Telemetry<RT>.Tag(Tags.Of((TelemetryNames.SpamVerdict, SpamTelemetry.Of(verdict)),
            (TelemetryNames.SpamPoints, verdict is SpamVerdict.Spam(var points) ? (long)Math.Round(points) : null)));

    /// <summary>What was done about caught spam: on the root span, and counted.</summary>
    public static Eff<RT, Unit> Caught(SpamOutcome outcome) =>
        from _ in Telemetry<RT>.Tag(Tags.Of((TelemetryNames.SpamOutcome, SpamTelemetry.Of(outcome))))
        from __ in Telemetry<RT>.Count(Counter.SpamCaught,
            Tags.Of((TelemetryNames.SpamOutcome, SpamTelemetry.Of(outcome))))
        select unit;
}
