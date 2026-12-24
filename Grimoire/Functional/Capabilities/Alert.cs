// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using LanguageExt;

namespace Grimoire.Functional.Capabilities;

/// <summary>A problem for the bot's operators: posted at once when urgent, reported daily when a warning.</summary>
public sealed record Alert
{
    public required AlertSeverity Severity { get; init; }

    public required AlertType Type { get; init; }

    public required string Message { get; init; }

    /// <summary>Splits one <see cref="Type" /> into separate problems, such as the command's name.</summary>
    public Option<string> Discriminator { get; init; }

    public Option<Exception> Exception { get; init; }

    public Option<GuildId> Guild { get; init; }

    /// <summary>
    ///     The id the alert quotes as "[Id …]": the trace id when the alert was raised inside a span. An urgent alert
    ///     links to the trace when <c>telemetryTraceUrl</c> is set.
    /// </summary>
    public Option<string> TraceId { get; init; }

    public AlertKey Key => AlertKey.Of(this.Type, this.Discriminator, this.Exception);
}

/// <summary>
///     "The same problem": 16 hex characters of a SHA-256 over the type, the discriminator, the exception's type and
///     its top Grimoire stack frame.
/// </summary>
public readonly record struct AlertKey
{
    private AlertKey(string value)
    {
        this.Value = value;
    }

    public string Value { get; }

    [Pure]
    public static AlertKey Of(
        AlertType type,
        Option<string> discriminator,
        Option<Exception> exception
    )
    {
        var raw =
            $"{type}|{discriminator.IfNone("")}|"
            + $"{exception.Bind(e => Optional(e.GetType().FullName)).IfNone("")}|"
            + $"{exception.Bind(TopFrame).IfNone("")}";
        return new AlertKey(
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..16]
        );
    }

    internal static AlertKey FromDatabase(string value) => new(value);

    public override string ToString() => this.Value;

    private static Option<string> TopFrame(Exception exception) =>
        Optional(exception.StackTrace)
            .Bind(trace =>
                toSeq(trace.Split('\n'))
                    .Map(line => line.Trim())
                    .Find(line => line.StartsWith("at Grimoire", StringComparison.Ordinal))
            )
            .Map(frame => frame.Split(" in ", 2)[0]);
}

/// <summary>The closed set of alert types. Stored and tagged by name.</summary>
public enum AlertType
{
    BackgroundTaskFailure,
    BackgroundTaskItemFailure,
    CommandReplyFailure,
    CompactionMismatch,
    EventHandlerFailure,
    GatewayDisconnected,
    GatewayError,
    GatewayResumed,
    GatewaySessionRecreated,
    GuildIssue,
    InteractionAnswerFailure,
    ModerationDirectMessageFailure,
    PluralKitLookupFailed,
    SlowCommand,
    Unavailable,
    UnhandledException,
}

public enum AlertSeverity
{
    /// <summary>Batched, stored, and shown in the daily warning report.</summary>
    Warning,

    /// <summary>Posted to the urgent channel as soon as it's raised, at most once in five minutes per problem.</summary>
    Urgent,
}

/// <summary>An exception's full type name, cut to 300 characters.</summary>
public readonly record struct ExceptionTypeName
{
    [Pure]
    public static ExceptionTypeName Of(Exception exception) =>
        FromDatabase(exception.GetType().FullName ?? exception.GetType().Name);

    private ExceptionTypeName(string value)
    {
        this.Value = value;
    }

    public string Value { get; }

    internal static ExceptionTypeName FromDatabase(string value) =>
        new(value.Length > MaxLength ? value[..MaxLength] : value);

    public const int MaxLength = 300;

    public override string ToString() => this.Value;
}

/// <summary>How many times a warning happened: at least 1.</summary>
public readonly record struct OccurrenceCount
{
    private OccurrenceCount(int value)
    {
        this.Value = value;
    }

    public int Value { get; }

    public static OccurrenceCount One { get; } = new(1);

    [Pure]
    public static Validation<Error, OccurrenceCount> From(int value) =>
        value >= 1
            ? Success<Error, OccurrenceCount>(new OccurrenceCount(value))
            : Fail<Error, OccurrenceCount>(
                new Invalid($"A warning happens at least once, not {value} times.")
            );

    public static OccurrenceCount operator +(OccurrenceCount a, OccurrenceCount b) =>
        new(a.Value + b.Value);

    internal static OccurrenceCount FromDatabase(int value) =>
        value >= 1
            ? new OccurrenceCount(value)
            : throw new InvariantViolationException($"A stored warning has a count of {value}.");

    public override string ToString() => this.Value.ToString(CultureInfo.InvariantCulture);
}
