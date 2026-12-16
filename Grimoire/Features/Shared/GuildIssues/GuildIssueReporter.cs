// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Alerts;
using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Enums;
using Microsoft.Extensions.Logging;

namespace Grimoire.Features.Shared.GuildIssues;

/// <summary>
///     Reports a guild issue: records it for the guild for a week, counts it in the daily warning report, and posts it
///     to the moderation log at most once a day per problem.
/// </summary>
/// <remarks>
///     Records through the database and telemetry capabilities directly, not a runtime: the runtime's environment
///     holds the guild issue capability, which holds this reporter.
/// </remarks>
public sealed partial class GuildIssueReporter(
    GuildLog guildLog,
    IAlertSender alerts,
    IDatabaseIO database,
    ITelemetryIO telemetry,
    ILogger<GuildIssueReporter> logger,
    TimeProvider timeProvider)
{
    /// <summary>The post's footer, for every issue.</summary>
    public const string Footer =
        "Shown at most once a day for each problem. /Diagnostics Check lists every problem; /Diagnostics Fix fixes "
        + "what I can.";

    private readonly GuildIssueThrottle _throttle = new(timeProvider);

    /// <summary>
    ///     Records the problem and counts it in the daily warning report every time, but only posts to the guild's
    ///     Moderation log once a day per problem. A failed record is logged and never stops the post.
    /// </summary>
    public async Task ReportAsync(GuildIssue issue, CancellationToken cancellationToken = default)
    {
        LogIssue(logger, issue.GuildId, issue.Code);
        await RecordAsync(issue, cancellationToken);
        alerts.Send(new Alert
        {
            Severity = AlertSeverity.Warning,
            Type = "GuildIssue",
            Discriminator = issue.Code,
            Message = issue.Summary,
            GuildId = issue.GuildId
        });

        if (this._throttle.TryAcquire(issue.GuildId, issue.Code) is not { } repeats)
            return;

        await guildLog.SendLogMessageAsync(new GuildLogTextMessage
        {
            GuildId = issue.GuildId,
            GuildLogType = GuildLogType.Moderation,
            Color = GrimoireColor.Yellow,
            Title = "Setup problem",
            Description = $"{issue.Summary}\n{FixLine(issue)}"
                          + (repeats > 0
                              ? $"\nThis happened {repeats} more time(s) since it was last shown."
                              : string.Empty),
            Footer = Footer
        }, cancellationToken);
    }

    /// <summary>
    ///     Who fixes it: <c>/Diagnostics Fix</c>, likely, with the hand fix kept; or the hand fix alone.
    /// </summary>
    [Pure]
    public static string FixLine(GuildIssue issue) => issue.Fix switch
    {
        IssueFix.DiagnosticsFix =>
            "**Fix:** run `/Diagnostics Fix`, which can likely do this for you. If it can't, it'll say what's left, "
            + $"or do it by hand: {Uncapitalised(issue.SuggestedFix)}",
        IssueFix.ByHand => $"**Fix (by hand):** {issue.SuggestedFix}",
        _ => throw new UnreachableException($"Unhandled issue fix {issue.Fix}.")
    };

    private async Task RecordAsync(GuildIssue issue, CancellationToken cancellationToken)
    {
        var sql = GuildIssueSql.Record(issue, timeProvider.GetUtcNow());
        using var linkedEnvIO = LinkedEnvIO.To(cancellationToken);
        string outcome;
        try
        {
            await DbCalls.Run(database, telemetry, sql, db => db.Execute(sql)).RunAsync(linkedEnvIO.Env);
            outcome = "recorded";
        }
        catch (Exception exception) when (exception is not OperationCanceledException
                                          || !cancellationToken.IsCancellationRequested)
        {
            LogRecordFailed(logger, exception, issue.GuildId, issue.Code);
            outcome = "failed";
        }

        telemetry.Count(Counter.GuildIssuesRecorded, Tags.Of((TelemetryNames.GuildIssueOutcome, outcome))).Run();
    }

    private static string Uncapitalised(string text) =>
        text.Length > 1 && char.IsUpper(text[0]) && !char.IsUpper(text[1])
            ? char.ToLowerInvariant(text[0]) + text[1..]
            : text;

    [LoggerMessage(LogLevel.Warning, "Guild {GuildId} has a setup problem: {Code}")]
    private static partial void LogIssue(ILogger logger, GuildId guildId, string code);

    [LoggerMessage(LogLevel.Error, "Could not record setup problem {Code} for guild {GuildId}; posting it anyway")]
    private static partial void LogRecordFailed(ILogger logger, Exception exception, GuildId guildId, string code);
}
