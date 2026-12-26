// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Enums;
using LanguageExt;
using LanguageExt.Traits;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Shared.GuildIssues;

/// <summary>
///     Starts each report detached, in its own root span linked to the span that reported it, and returns without
///     waiting. The runtime is resolved on first use: it holds this capability.
/// </summary>
public sealed partial class LiveGuildIssueIO(
    IServiceProvider services,
    ILogger<LiveGuildIssueIO> logger
) : IGuildIssueIO
{
    public IO<Unit> Report(GuildIssue issue) =>
        IO.lift(() =>
        {
            _ = this.ReportAsync(issue);
            return unit;
        });

    /// <summary>The report, for a caller that waits for it. Never throws: a failure is logged.</summary>
    internal async Task ReportAsync(GuildIssue issue)
    {
        var origin = Activity.Current?.Context;
        await Task.Yield();
        try
        {
            using var envIO = EnvIO.New();
            await ReportIssue<GrimoireRuntime>
                .Traced(issue, origin is { } context && context != default ? Some(context) : None)
                .RunAsync(new GrimoireRuntime(services.GetRequiredService<GrimoireEnv>()), envIO);
        }
        catch (Exception exception)
        {
            LogReportFailure(logger, exception, issue.GuildId, issue.Code);
        }
    }

    [LoggerMessage(LogLevel.Error, "Could not report setup problem {Code} for guild {GuildId}")]
    private static partial void LogReportFailure(
        ILogger logger,
        Exception exception,
        GuildId guildId,
        string code
    );
}

/// <summary>
///     Reports a guild issue: logs it, records it for the guild for a week, counts it in the daily warning report, and
///     posts it to the moderation log at most once a day per problem. The day is taken only when the post went out. A
///     missing or refused moderation log is recorded as its own issue without a post, once.
/// </summary>
public static class ReportIssue<RT>
    where RT : Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, ILogIO>,
        Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, IAlertIO>,
        Has<Eff<RT>, IIssueThrottleIO>,
        Has<Eff<RT>, ISettingsIO>,
        Has<Eff<RT>, IDiscordIO>
{
    /// <summary>The report in its root span, counted by what came of the post.</summary>
    public static Eff<RT, IssuePost> Traced(GuildIssue issue, Option<ActivityContext> origin) =>
        Telemetry<RT>.Span(
            Operation.GuildIssue(issue.GuildId, GuildIssueTelemetry.Code(issue.Code)) with
            {
                LinkedTo = origin,
            },
            from post in Run(issue)
            from _ in Telemetry<RT>.Tag(GuildIssueTelemetry.Post(post))
            from __ in Telemetry<RT>.Count(Counter.GuildIssuePosts, GuildIssueTelemetry.Post(post))
            select post,
            GuildIssueTelemetry.Label
        );

    public static Eff<RT, IssuePost> Run(GuildIssue issue) =>
        from _ in RecordOnly(issue)
        from now in Clock<RT>.UtcNow
        from claim in IssueThrottles<RT>.Claim(issue.GuildId, issue.Code, now)
        from post in Claimed(issue, claim, now)
        select post;

    /// <summary>The log line, the record and the warning; no throttle and no post. A failed record is logged.</summary>
    public static Eff<RT, Unit> RecordOnly(GuildIssue issue) =>
        from _ in Log<RT>.Warning(
            Category,
            None,
            "Guild {GuildId} has a setup problem: {Code}",
            issue.GuildId,
            issue.Code
        )
        from now in Clock<RT>.UtcNow
        from recorded in Boundary<RT>.Attempt(Db<RT>.Execute(GuildIssueSql.Record(issue, now)))
        from __ in recorded.Match(
            _ => Counted("recorded"),
            error =>
                Log<RT>
                    .Error(
                        Category,
                        Boundary<RT>.ExceptionOf(error),
                        "Could not record setup problem {Code} for guild {GuildId}; posting it anyway: {Reason}",
                        issue.Code,
                        issue.GuildId,
                        error.Message
                    )
                    .Bind(_ => Counted("failed"))
        )
        from ___ in Alerts<RT>.Send(
            new Alert
            {
                Severity = AlertSeverity.Warning,
                Type = AlertType.GuildIssue,
                Discriminator = issue.Code,
                Message = issue.Summary,
                Guild = issue.GuildId,
            }
        )
        select unit;

    private const string Category = "Grimoire.Features.Shared.GuildIssues.ReportIssue";

    private static Eff<RT, Unit> Counted(string outcome) =>
        Telemetry<RT>.Count(
            Counter.GuildIssuesRecorded,
            Tags.Of((GuildIssueTelemetry.GuildIssueOutcome, outcome))
        );

    private static Eff<RT, IssuePost> Claimed(
        GuildIssue issue,
        IssueClaim claim,
        DateTimeOffset now
    ) =>
        claim switch
        {
            IssueClaim.Post(var repeats) => from result in Boundary<RT>.Attempt(
                Post(issue, repeats, now)
            )
            from post in result.Match(Eff<RT, IssuePost>.Pure, error => Failed(issue, error))
            from _ in Settle(issue, post, now)
            select post,
            IssueClaim.Hold => Eff<RT, IssuePost>.Pure(IssuePost.Held),
        };

    private static Eff<RT, IssuePost> Post(GuildIssue issue, int repeats, DateTimeOffset now) =>
        from channel in LogChannels<RT>.Of(issue.GuildId, GuildLogType.Moderation)
        from post in channel.Match(
            modLog => Send(issue, modLog, repeats, now),
            () => Eff<RT, IssuePost>.Pure(IssuePost.NoLog)
        )
        select post;

    private static Eff<RT, IssuePost> Send(
        GuildIssue issue,
        ChannelId modLog,
        int repeats,
        DateTimeOffset now
    ) =>
        from result in Boundary<RT>.Attempt(
            Discord<RT>.SendMessage(modLog, ReportIssue.Post(issue, repeats, now))
        )
        from post in result.Match(
            _ => Eff<RT, IssuePost>.Pure(IssuePost.Posted),
            error => Refused(issue, modLog, error)
        )
        select post;

    /// <summary>
    ///     A missing or refused mod log, recorded as its own issue without a post; not again when this report is that
    ///     issue.
    /// </summary>
    private static Eff<RT, IssuePost> Refused(GuildIssue issue, ChannelId modLog, Error error) =>
        error switch
        {
            NotFound => RecordLogIssue(
                issue,
                GuildIssueCatalog.LogChannelMissing(issue.GuildId, GuildLogType.Moderation, modLog),
                IssuePost.NotFound
            ),
            Forbidden => RecordLogIssue(
                issue,
                GuildIssueCatalog.LogChannelCannotPost(
                    issue.GuildId,
                    GuildLogType.Moderation,
                    modLog
                ),
                IssuePost.Refused
            ),
            _ => Eff<RT, IssuePost>.Fail(error),
        };

    private static Eff<RT, IssuePost> RecordLogIssue(
        GuildIssue issue,
        GuildIssue logIssue,
        IssuePost post
    ) => Effect.Unless(logIssue.Code == issue.Code, RecordOnly(logIssue)).Map(_ => post);

    private static Eff<RT, IssuePost> Failed(GuildIssue issue, Error error) =>
        Log<RT>
            .Warning(
                Category,
                Boundary<RT>.ExceptionOf(error),
                "Could not post setup problem {Code} for guild {GuildId} to its moderation log: {Reason}",
                issue.Code,
                issue.GuildId,
                error.Message
            )
            .Map(_ => IssuePost.Failed);

    /// <summary>The claim taken for good when the post went out, given back otherwise.</summary>
    private static Eff<RT, Unit> Settle(GuildIssue issue, IssuePost post, DateTimeOffset now) =>
        post is IssuePost.Posted
            ? IssueThrottles<RT>.Shown(issue.GuildId, issue.Code, now)
            : IssueThrottles<RT>.Release(issue.GuildId, issue.Code);
}

/// <summary>What came of a guild issue's mod log post, for <c>grimoire.issue.post</c>.</summary>
public enum IssuePost
{
    Posted,
    Held,
    NoLog,
    NotFound,
    Refused,
    Failed,
}

public static class ReportIssue
{
    /// <summary>
    ///     Who fixes it: <c>/Diagnostics Fix</c>, likely, with the hand fix kept; or the hand fix alone.
    /// </summary>
    [Pure]
    public static string FixLine(GuildIssue issue) =>
        issue.Fix switch
        {
            IssueFix.DiagnosticsFix =>
                "**Fix:** run `/Diagnostics Fix`, which can likely do this for you. If it can't, it'll say what's left, "
                    + $"or do it by hand: {Uncapitalised(issue.SuggestedFix)}",
            IssueFix.ByHand => $"**Fix (by hand):** {issue.SuggestedFix}",
            _ => throw new UnreachableException($"Unhandled issue fix {issue.Fix}."),
        };

    /// <summary>The problem, who fixes it, how often it happened since it was last shown, and the footer.</summary>
    [Pure]
    public static DiscordMessageBuilder Post(GuildIssue issue, int repeats, DateTimeOffset at) =>
        new DiscordMessageBuilder().AddEmbed(
            new DiscordEmbedBuilder()
                .WithAuthor("Setup problem")
                .WithColor(GrimoireColor.Yellow)
                .WithDescription($"{issue.Summary}\n{FixLine(issue)}{RepeatLine(repeats)}")
                .WithFooter(Footer)
                .WithTimestamp(at)
        );

    /// <summary>"This happened 1 more time since it was last shown", or nothing for none.</summary>
    [Pure]
    public static string RepeatLine(int repeats) =>
        repeats > 0
            ? $"\nThis happened {repeats} more {(repeats == 1 ? "time" : "times")} since it was last shown."
            : string.Empty;

    /// <summary>The post's footer, for every issue.</summary>
    public const string Footer =
        "Shown at most once a day for each problem. /Diagnostics Check lists every problem; /Diagnostics Fix fixes "
        + "what I can.";

    [Pure]
    private static string Uncapitalised(string text) =>
        text.Length > 1 && char.IsUpper(text[0]) && !char.IsUpper(text[1])
            ? char.ToLowerInvariant(text[0]) + text[1..]
            : text;
}
