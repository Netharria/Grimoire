// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Alerts;
using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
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
public sealed partial class LiveGuildIssueIO(IServiceProvider services, ILogger<LiveGuildIssueIO> logger)
    : IGuildIssueIO
{
    public IO<Unit> Report(GuildIssue issue) =>
        IO.lift(() =>
        {
            _ = ReportAsync(issue);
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
            await ReportIssue<GrimoireRuntime>.Traced(issue, origin is { } context && context != default
                    ? Some(context)
                    : None)
                .RunAsync(new GrimoireRuntime(services.GetRequiredService<GrimoireEnv>()), envIO);
        }
        catch (Exception exception)
        {
            LogReportFailure(logger, exception, issue.GuildId, issue.Code);
        }
    }

    [LoggerMessage(LogLevel.Error, "Could not report setup problem {Code} for guild {GuildId}")]
    private static partial void LogReportFailure(ILogger logger, Exception exception, GuildId guildId, string code);
}

/// <summary>What came of a guild issue's mod log post, for <c>grimoire.issue.post</c>.</summary>
public enum IssuePost
{
    Posted,
    Held,
    NoLog,
    NotFound,
    Refused,
    Failed
}

/// <summary>
///     Reports a guild issue: logs it, records it for the guild for a week, counts it in the daily warning report, and
///     posts it to the moderation log at most once a day per problem. The day is taken only when the post went out. A
///     missing or refused moderation log is recorded as its own issue without a post, once.
/// </summary>
public static class ReportIssue<RT>
    where RT : Has<Eff<RT>, ITimeIO>, Has<Eff<RT>, ILogIO>, Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>,
    Has<Eff<RT>, IAlertIO>, Has<Eff<RT>, IIssueThrottleIO>, Has<Eff<RT>, ISettingsIO>, Has<Eff<RT>, IDiscordIO>
{
    private const string Category = "Grimoire.Features.Shared.GuildIssues.ReportIssue";

    /// <summary>The report in its root span, counted by what came of the post.</summary>
    public static Eff<RT, IssuePost> Traced(GuildIssue issue, Option<ActivityContext> origin) =>
        Telemetry<RT>.Span(Operation.GuildIssue(issue.GuildId, IssueTelemetry.Code(issue.Code)) with
            {
                LinkedTo = origin
            },
            from post in Run(issue)
            from _ in Telemetry<RT>.Tag(IssueTelemetry.Post(post))
            from __ in Telemetry<RT>.Count(Counter.GuildIssuePosts, IssueTelemetry.Post(post))
            select post,
            IssueTelemetry.Label);

    public static Eff<RT, IssuePost> Run(GuildIssue issue) =>
        from _ in RecordOnly(issue)
        from now in Clock<RT>.UtcNow
        from claim in IssueThrottles<RT>.Claim(issue.GuildId, issue.Code, now)
        from post in Claimed(issue, claim, now)
        select post;

    /// <summary>The log line, the record and the warning; no throttle and no post. A failed record is logged.</summary>
    public static Eff<RT, Unit> RecordOnly(GuildIssue issue) =>
        from _ in Log<RT>.Warning(Category, None, "Guild {GuildId} has a setup problem: {Code}", issue.GuildId,
            issue.Code)
        from now in Clock<RT>.UtcNow
        from recorded in Boundary<RT>.Attempt(Db<RT>.Execute(GuildIssueSql.Record(issue, now)))
        from __ in recorded.Match(
            _ => Counted("recorded"),
            error => Log<RT>.Error(Category, Boundary<RT>.ExceptionOf(error),
                    "Could not record setup problem {Code} for guild {GuildId}; posting it anyway: {Reason}",
                    issue.Code, issue.GuildId, error.Message)
                .Bind(_ => Counted("failed")))
        from ___ in Alerts<RT>.Send(new Alert
        {
            Severity = AlertSeverity.Warning,
            Type = AlertType.GuildIssue,
            Discriminator = issue.Code,
            Message = issue.Summary,
            Guild = issue.GuildId
        })
        select unit;

    private static Eff<RT, Unit> Counted(string outcome) =>
        Telemetry<RT>.Count(Counter.GuildIssuesRecorded, Tags.Of((TelemetryNames.GuildIssueOutcome, outcome)));

    private static Eff<RT, IssuePost> Claimed(GuildIssue issue, IssueClaim claim, DateTimeOffset now) =>
        claim switch
        {
            IssueClaim.Post(var repeats) =>
                from result in Boundary<RT>.Attempt(Post(issue, repeats, now))
                from post in result.Match(Eff<RT, IssuePost>.Pure, error => Failed(issue, error))
                from _ in Settle(issue, post, now)
                select post,
            _ => Eff<RT, IssuePost>.Pure(IssuePost.Held)
        };

    /// <summary>The claim taken for good when the post went out, given back otherwise.</summary>
    private static Eff<RT, Unit> Settle(GuildIssue issue, IssuePost post, DateTimeOffset now) =>
        post is IssuePost.Posted
            ? IssueThrottles<RT>.Shown(issue.GuildId, issue.Code, now)
            : IssueThrottles<RT>.Release(issue.GuildId, issue.Code);

    private static Eff<RT, IssuePost> Post(GuildIssue issue, int repeats, DateTimeOffset now) =>
        from channel in LogChannels<RT>.Of(issue.GuildId, GuildLogType.Moderation)
        from post in channel.Match(
            modLog => Send(issue, modLog, repeats, now),
            () => Eff<RT, IssuePost>.Pure(IssuePost.NoLog))
        select post;

    private static Eff<RT, IssuePost> Send(GuildIssue issue, ChannelId modLog, int repeats, DateTimeOffset now) =>
        from result in Boundary<RT>.Attempt(Discord<RT>.SendMessage(modLog,
            GuildIssueEmbeds.Post(issue, repeats, now)))
        from post in result.Match(_ => Eff<RT, IssuePost>.Pure(IssuePost.Posted),
            error => Refused(issue, modLog, error))
        select post;

    /// <summary>
    ///     A missing or refused mod log, recorded as its own issue without a post; not again when this report is that
    ///     issue.
    /// </summary>
    private static Eff<RT, IssuePost> Refused(GuildIssue issue, ChannelId modLog, Error error) =>
        error switch
        {
            NotFound => RecordLogIssue(issue,
                GuildIssueCatalog.LogChannelMissing(issue.GuildId, GuildLogType.Moderation, modLog),
                IssuePost.NotFound),
            Forbidden => RecordLogIssue(issue,
                GuildIssueCatalog.LogChannelCannotPost(issue.GuildId, GuildLogType.Moderation, modLog),
                IssuePost.Refused),
            _ => Eff<RT, IssuePost>.Fail(error)
        };

    private static Eff<RT, IssuePost> RecordLogIssue(GuildIssue issue, GuildIssue logIssue, IssuePost post) =>
        Effect.Unless(logIssue.Code == issue.Code, RecordOnly(logIssue)).Map(_ => post);

    private static Eff<RT, IssuePost> Failed(GuildIssue issue, Error error) =>
        Log<RT>.Warning(Category, Boundary<RT>.ExceptionOf(error),
                "Could not post setup problem {Code} for guild {GuildId} to its moderation log: {Reason}",
                issue.Code, issue.GuildId, error.Message)
            .Map(_ => IssuePost.Failed);
}

/// <summary>Whether a guild issue is posted now, and how many unposted repeats it reports.</summary>
public abstract record IssueClaim
{
    private IssueClaim()
    {
    }

    public sealed record Post(int Repeats) : IssueClaim;

    public sealed record Hold : IssueClaim;
}

/// <summary>When an issue was last posted, its repeats since, and whether a post of it is in flight.</summary>
public sealed record IssueShown(Option<DateTimeOffset> LastShown, int Repeats, bool Posting);

/// <summary>
///     Each guild's problems as posted to its moderation log: each at most once a day. A claim marks a post in flight,
///     which holds every other report of the problem until it's shown or released. Immutable.
/// </summary>
public sealed record IssueThrottle(HashMap<(GuildId Guild, string Code), IssueShown> Entries)
{
    public const int PruneThreshold = 1000;
    public static readonly TimeSpan Window = TimeSpan.FromDays(1);

    public static IssueThrottle Empty { get; } = new(HashMap<(GuildId, string), IssueShown>());

    /// <summary>
    ///     Post when the problem wasn't shown in the last day and no post of it is in flight, claiming it; otherwise
    ///     hold, counting one more repeat.
    /// </summary>
    [Pure]
    public (IssueThrottle Throttle, IssueClaim Claim) Claim(GuildId guild, string code, DateTimeOffset now)
    {
        var key = (guild, code);
        var entry = Entries.Find(key).IfNone(new IssueShown(None, 0, false));
        var held = entry.Posting || entry.LastShown.Exists(shown => now - shown < Window);
        return held
            ? (new IssueThrottle(Entries.AddOrUpdate(key, entry with { Repeats = entry.Repeats + 1 })),
                new IssueClaim.Hold())
            : (new IssueThrottle(Entries.AddOrUpdate(key, entry with { Posting = true })),
                new IssueClaim.Post(entry.Repeats));
    }

    /// <summary>The claimed post went out: its day starts and its repeats are shown. Past 1,000, idle ones go.</summary>
    [Pure]
    public IssueThrottle Shown(GuildId guild, string code, DateTimeOffset now)
    {
        var kept = Entries.Count >= PruneThreshold
            ? Entries.Filter(entry => entry.Posting || entry.LastShown.Exists(shown => now - shown < Window))
            : Entries;
        return new IssueThrottle(kept.AddOrUpdate((guild, code), new IssueShown(now, 0, false)));
    }

    /// <summary>The claimed post didn't go out: the claim is given back, and the report counts as a repeat.</summary>
    [Pure]
    public IssueThrottle Release(GuildId guild, string code) =>
        new(Entries.Find((guild, code)).Match(
            entry => Entries.SetItem((guild, code), entry with { Posting = false, Repeats = entry.Repeats + 1 }),
            () => Entries));
}

/// <summary>The issue throttle, in memory.</summary>
public interface IIssueThrottleIO
{
    IO<IssueClaim> Claim(GuildId guild, string code, DateTimeOffset now);
    IO<Unit> Shown(GuildId guild, string code, DateTimeOffset now);
    IO<Unit> Release(GuildId guild, string code);
}

public sealed class LiveIssueThrottleIO : IIssueThrottleIO
{
    private readonly Atom<IssueThrottle> _throttle = Atom(IssueThrottle.Empty);

    public IO<IssueClaim> Claim(GuildId guild, string code, DateTimeOffset now) =>
        IO.lift(() =>
        {
            IssueClaim claim = new IssueClaim.Hold();
            this._throttle.Swap(throttle =>
            {
                (var next, claim) = throttle.Claim(guild, code, now);
                return next;
            });
            return claim;
        });

    public IO<Unit> Shown(GuildId guild, string code, DateTimeOffset now) =>
        IO.lift(() =>
        {
            this._throttle.Swap(throttle => throttle.Shown(guild, code, now));
            return unit;
        });

    public IO<Unit> Release(GuildId guild, string code) =>
        IO.lift(() =>
        {
            this._throttle.Swap(throttle => throttle.Release(guild, code));
            return unit;
        });
}

/// <summary>The issue throttle, as effects.</summary>
public static class IssueThrottles<RT> where RT : Has<Eff<RT>, IIssueThrottleIO>
{
    private static Eff<RT, IIssueThrottleIO> Trait => Has<Eff<RT>, RT, IIssueThrottleIO>.ask.As();

    public static Eff<RT, IssueClaim> Claim(GuildId guild, string code, DateTimeOffset now) =>
        Trait.Bind(throttle => throttle.Claim(guild, code, now));

    public static Eff<RT, Unit> Shown(GuildId guild, string code, DateTimeOffset now) =>
        Trait.Bind(throttle => throttle.Shown(guild, code, now));

    public static Eff<RT, Unit> Release(GuildId guild, string code) =>
        Trait.Bind(throttle => throttle.Release(guild, code));
}

/// <summary>The guild issue tags. Pure.</summary>
public static class IssueTelemetry
{
    /// <summary>The catalog's code without its id or name suffix: "log.cannot-post", "bot-missing-permissions".</summary>
    [Pure]
    public static string Code(string code) => code.Split(':', 2)[0];

    [Pure]
    public static string Label(IssuePost post) => post switch
    {
        IssuePost.Posted => "posted",
        IssuePost.Held => "held",
        IssuePost.NoLog => "no_log",
        IssuePost.NotFound => "not_found",
        IssuePost.Refused => "refused",
        _ => "failed"
    };

    [Pure]
    public static Tags Post(IssuePost post) => Tags.Of((TelemetryNames.IssuePost, Label(post)));
}
