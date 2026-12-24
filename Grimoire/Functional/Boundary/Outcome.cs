// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;

namespace Grimoire.Functional.Boundary;

public static class Outcome
{
    /// <summary>
    ///     The case of an error. A <c>ManyErrors</c> takes its worst case: Cancelled (shutdown), then Defect, then
    ///     Unavailable, then Forbidden, then Invalid, then NotFound. Any error that isn't one of the four Grimoire cases
    ///     is a defect, including language-ext's <c>Errors.None</c> from an <c>Option</c> bound without
    ///     <c>Effect.Require</c>. A cancellation is <c>Cancelled</c> only while the bot shuts down; otherwise it, and a
    ///     timeout, mean a dependency was too slow: <c>Unavailable</c>.
    /// </summary>
    [Pure]
    public static CommandOutcome Classify(Error error, bool shuttingDown) =>
        error.AsIterable().Select(single => CaseOf(single, shuttingDown)).ToArray() switch
        {
            [] => CommandOutcome.Defect,
            var cases => cases.MaxBy(Severity),
        };

    private static CommandOutcome CaseOf(Error error, bool shuttingDown) =>
        error switch
        {
            GrimoireError grimoire => grimoire switch
            {
                Invalid => CommandOutcome.Invalid,
                NotFound => CommandOutcome.NotFound,
                Forbidden => CommandOutcome.Forbidden,
                Unavailable => CommandOutcome.Unavailable,
            },
            _ when IsCancellation(error) => shuttingDown
                ? CommandOutcome.Cancelled
                : CommandOutcome.Unavailable,
            _ when error.Is(Errors.TimedOut) || error.HasException<TimeoutException>() =>
                CommandOutcome.Unavailable,
            _ => CommandOutcome.Defect,
        };

    private static bool IsCancellation(Error error) =>
        error.Is(Errors.Cancelled) || error.HasException<OperationCanceledException>();

    private static int Severity(CommandOutcome outcome) =>
        outcome switch
        {
            CommandOutcome.Cancelled => 6,
            CommandOutcome.Defect => 5,
            CommandOutcome.Unavailable => 4,
            CommandOutcome.Forbidden => 3,
            CommandOutcome.Invalid => 2,
            CommandOutcome.NotFound => 1,
            _ => 0,
        };

    /// <summary>
    ///     The single error <see cref="Classify" /> takes its case from: for a <c>ManyErrors</c>, its worst. The span's
    ///     tags are read from it.
    /// </summary>
    [Pure]
    public static Error WorstOf(Error error, bool shuttingDown) =>
        error.AsIterable().ToArray() switch
        {
            [] => error,
            var errors => errors.MaxBy(single => Severity(CaseOf(single, shuttingDown)))!,
        };

    /// <summary>
    ///     The alert type for a run that failed with <paramref name="outcome" />: a defect is an unhandled exception, an
    ///     outage is unavailable, anything else <paramref name="otherwise" />.
    /// </summary>
    [Pure]
    public static AlertType AlertTypeOf(CommandOutcome outcome, AlertType otherwise) =>
        outcome switch
        {
            CommandOutcome.Defect => AlertType.UnhandledException,
            CommandOutcome.Unavailable => AlertType.Unavailable,
            _ => otherwise,
        };

    /// <summary>True for the cases whose message is shown to the user.</summary>
    [Pure]
    public static bool IsRefusal(CommandOutcome outcome) =>
        outcome is CommandOutcome.Invalid or CommandOutcome.NotFound or CommandOutcome.Forbidden;
}

/// <summary>How a command run ended: for the reply, the "finished" log line and the span tag.</summary>
public enum CommandOutcome
{
    Success,

    /// <summary>A private command run as text: reacted 🔒 and didn't run.</summary>
    PrivateOnText,

    /// <summary>A text command from a member a thread lock applies to: didn't run and didn't answer.</summary>
    ThreadLocked,
    Invalid,
    NotFound,
    Forbidden,
    Unavailable,
    Defect,

    /// <summary>The bot is shutting down.</summary>
    Cancelled,

    CheckFailed,
    ParseError,
    BotMissingPermissions,
}
