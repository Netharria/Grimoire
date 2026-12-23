// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Runtime;
using LanguageExt;

namespace Grimoire.Functional.Telemetry;

/// <summary>The outcome, status and tags of a finished operation. Pure.</summary>
public static class SpanResult
{
    public static SpanEnd Of<A>(Fin<A> result, bool shuttingDown, Func<A, SpanEnd> ended) =>
        result.Match(ended, error => OfError(error, shuttingDown));

    /// <summary>A success, labelled: "Success", or a value's own case such as <c>NotProxied</c>.</summary>
    public static SpanEnd Succeeded(string outcome = Success) =>
        new(outcome, false, Tags.Empty, None, None);

    public const string Success = "Success";

    /// <summary>For a root span, whose result is the boundary's outcome: the child that failed has the details.</summary>
    public static SpanEnd Of(CommandOutcome outcome) =>
        new(
            outcome.ToString(),
            IsFault(outcome),
            Tags.Empty,
            IsFault(outcome) ? Some(outcome.ToString()) : None,
            None
        );

    public static SpanEnd OfError(Error error, bool shuttingDown)
    {
        var outcome = Outcome.Classify(error, shuttingDown);
        if (outcome is CommandOutcome.Cancelled)
            return new SpanEnd(outcome.ToString(), false, Tags.Empty, None, None);

        var tags = TelemetryTags.Of(error, shuttingDown);
        if (!IsFault(outcome))
            return new SpanEnd(outcome.ToString(), false, tags, None, None);

        var worst = Outcome.WorstOf(error, shuttingDown);
        var exception = Boundary<GrimoireRuntime>.ExceptionOf(worst);
        var errorType =
            outcome is CommandOutcome.Defect
                ? exception.Map(value => value.GetType().Name).IfNone(nameof(CommandOutcome.Defect))
                : outcome.ToString();
        return new SpanEnd(outcome.ToString(), true, tags, errorType, exception);
    }

    private static bool IsFault(CommandOutcome outcome) =>
        outcome is CommandOutcome.Unavailable or CommandOutcome.Defect;
}

/// <summary>How a finished operation looks in its span and its metric.</summary>
/// <param name="Outcome">The <c>grimoire.outcome</c> tag: a <c>CommandOutcome</c> name, or a value's own label.</param>
/// <param name="IsError">Status error: only an outage or a defect. A refusal isn't a fault.</param>
/// <param name="Tags">The tags read from the error, if any.</param>
/// <param name="ErrorType">The <c>error.type</c> tag, set only when <paramref name="IsError" />.</param>
/// <param name="Exception">The exception to record on the span, for outages and defects.</param>
public sealed record SpanEnd(
    string Outcome,
    bool IsError,
    Tags Tags,
    Option<string> ErrorType,
    Option<Exception> Exception
);
