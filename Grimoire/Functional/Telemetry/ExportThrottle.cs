// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Diagnostics.Tracing;
using System.Globalization;
using LanguageExt;

namespace Grimoire.Functional.Telemetry;

/// <summary>Which OpenTelemetry SDK warnings <see cref="ExportHealth" /> writes, and how. Pure.</summary>
public static class ExportThrottle
{
    /// <summary>The least time between two log lines for the same kind of warning.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    /// <summary>Whether an EventSource is one of the OpenTelemetry SDK's.</summary>
    [Pure]
    public static bool Listens(string sourceName) =>
        sourceName.StartsWith("OpenTelemetry-", StringComparison.Ordinal);

    /// <summary>
    ///     Whether an event is written: a warning or worse whose kind wasn't written within <see cref="Every" /> of
    ///     <paramref name="now" />.
    /// </summary>
    [Pure]
    public static bool Writes(
        EventLevel level,
        Option<DateTimeOffset> lastWritten,
        DateTimeOffset now
    ) => level <= EventLevel.Warning && !lastWritten.Exists(last => now - last < Every);

    /// <summary>
    ///     The event's text: its template filled from its payload when it has both, else the template, the event's
    ///     name, or a generic phrase.
    /// </summary>
    [Pure]
    public static string MessageOf(
        string? template,
        IReadOnlyList<object?>? payload,
        string? eventName
    ) =>
        template is { Length: > 0 } && payload is { Count: > 0 }
            ? string.Format(CultureInfo.InvariantCulture, template, [.. payload])
            : template ?? eventName ?? "an SDK warning";
}
