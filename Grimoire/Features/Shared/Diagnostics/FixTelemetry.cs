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

namespace Grimoire.Features.Shared.Diagnostics;

/// <summary>Fix's tag values. Every value is bounded. Pure.</summary>
public static class FixTelemetry
{
    /// <summary>The counts on the command's root span: the writes by what became of them, and the problems before and after.</summary>
    [Pure]
    public static Tags Tags(FixOutcome outcome) =>
        Functional.Telemetry.Tags.Of(
            (TelemetryNames.DiagnosticsFixSteps, outcome.Results.Count),
            (TelemetryNames.DiagnosticsFixDone, outcome.Results.Count(result => result is StepResult.Done)),
            (TelemetryNames.DiagnosticsFixFailed, outcome.Results.Count(result => result is StepResult.Failed)),
            (TelemetryNames.DiagnosticsFixNotTried, outcome.Results.Count(result => result is StepResult.NotTried)),
            (TelemetryNames.DiagnosticsFixBlocked, outcome.Plan.Blocked.Count),
            (TelemetryNames.DiagnosticsProblemsBefore, outcome.FoundProblems),
            (TelemetryNames.DiagnosticsProblemsAfter, outcome.LeftProblems),
            (TelemetryNames.DiagnosticsFixStopped, outcome.StoppedByOutage));

    /// <summary>One write's counter tags, one set per purpose: what it's for and what became of it.</summary>
    [Pure]
    public static Seq<Tags> Write(StepResult result) =>
        toSeq(result.Step.Purposes).Map(purpose => Functional.Telemetry.Tags.Of(
            (TelemetryNames.DiagnosticsFixKind, purpose.Code),
            (TelemetryNames.DiagnosticsFixOutcome, result.Outcome)));
}

public static class FixTelemetry<RT> where RT : Has<Eff<RT>, ITelemetryIO>
{
    /// <summary>The run's tags on the root span, and each write counted.</summary>
    public static Eff<RT, Unit> Fixed(FixOutcome outcome) =>
        from _ in Telemetry<RT>.Tag(FixTelemetry.Tags(outcome))
        from __ in Counted(outcome.Results)
        select unit;

    private static Eff<RT, Unit> Counted(Seq<StepResult> results) =>
        results.Bind(FixTelemetry.Write).Fold(Effect.Done<RT>(), (counted, tags) => counted.Bind(_ =>
            Telemetry<RT>.Count(Counter.DiagnosticsFixWrites, tags)));
}
