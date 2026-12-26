// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using LanguageExt;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Grimoire.Features.Shared.Alerts;

/// <summary>
///     Where alerts go and when the daily report posts: <c>channelId</c> for urgent alerts, <c>warningChannelId</c> for
///     the report, <c>warningReportTimeUtc</c> (09:00 when unset) and <c>telemetryTraceUrl</c>. Read once, at startup.
/// </summary>
public sealed partial record AlertSettings(
    Option<ChannelId> UrgentChannel,
    Option<ChannelId> WarningChannel,
    TimeOnly ReportTime,
    Option<string> TraceUrl
)
{
    public const string UrgentChannelKey = "channelId";
    public const string WarningChannelKey = "warningChannelId";
    public const string ReportTimeKey = "warningReportTimeUtc";
    public const string TraceUrlKey = "telemetryTraceUrl";

    public static readonly TimeOnly DefaultReportTime = new(9, 0);

    /// <summary>No channels, the report at 09:00, no trace link.</summary>
    public static AlertSettings Off { get; } =
        new(Option<ChannelId>.None, Option<ChannelId>.None, DefaultReportTime, Option<string>.None);

    /// <summary>The settings from the four values, and a line for each one that is unset or can't be read.</summary>
    [Pure]
    public static (AlertSettings Settings, Seq<string> Problems) Parse(
        string? urgentChannel,
        string? warningChannel,
        string? reportTime,
        string? traceUrl
    )
    {
        var (urgent, urgentProblem) = Channel(
            urgentChannel,
            UrgentChannelKey,
            "Urgent alerts are off"
        );
        var (warning, warningProblem) = Channel(
            warningChannel,
            WarningChannelKey,
            "The daily warning report is off"
        );
        var (time, timeProblem) = Time(reportTime);
        return (
            new AlertSettings(
                urgent,
                warning,
                time,
                Optional(traceUrl).Filter(url => !string.IsNullOrWhiteSpace(url))
            ),
            toSeq([urgentProblem, warningProblem, timeProblem]).Somes()
        );
    }

    /// <summary>Reads the settings and logs a warning for each problem.</summary>
    public static AlertSettings FromConfiguration(
        IConfiguration configuration,
        ILogger<AlertSettings> logger
    )
    {
        var (settings, problems) = Parse(
            configuration[UrgentChannelKey],
            configuration[WarningChannelKey],
            configuration[ReportTimeKey],
            configuration[TraceUrlKey]
        );
        foreach (var problem in problems)
            LogProblem(logger, problem);
        return settings;
    }

    [LoggerMessage(LogLevel.Warning, "{Problem}")]
    private static partial void LogProblem(ILogger logger, string problem);

    private static (Option<ChannelId> Channel, Option<string> Problem) Channel(
        string? value,
        string key,
        string off
    )
    {
        if (string.IsNullOrWhiteSpace(value))
            return (Option<ChannelId>.None, Some($"{off}: {key} is not set."));
        var channel = ChannelId.TryParse(value);
        return (
            channel,
            channel.IsSome ? Option<string>.None : Some($"{off}: {key} is not a channel id.")
        );
    }

    private static (TimeOnly Time, Option<string> Problem) Time(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return (DefaultReportTime, Option<string>.None);
        return TimeOnly.TryParse(value, CultureInfo.InvariantCulture, out var time)
            ? (time, Option<string>.None)
            : (
                DefaultReportTime,
                Some($"{ReportTimeKey} is not a time; the daily warning report posts at 09:00 UTC.")
            );
    }
}
