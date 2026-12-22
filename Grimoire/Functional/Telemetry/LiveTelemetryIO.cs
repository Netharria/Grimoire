// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using Grimoire.Functional.Capabilities;
using LanguageExt;
using Unit = LanguageExt.Unit;

namespace Grimoire.Functional.Telemetry;

/// <summary>
///     The live telemetry capability: the only code that starts activities and records measurements for the effects.
///     A span runs its body inside one async method: <c>Activity.Current</c> is current for everything that method
///     awaits, and gone for the caller once it returns. A root operation starts a trace of its own, whatever is
///     current.
/// </summary>
internal sealed class LiveTelemetryIO(ActivitySource source, GrimoireMetrics metrics, TimeProvider time)
    : ITelemetryIO
{
    public IO<string> ErrorId => IO.lift(CurrentErrorId);

    public IO<A> Span<A>(Operation operation, IO<A> body, Func<A, SpanEnd> ended) =>
        IO.liftAsync(async env =>
            {
                var started = time.GetTimestamp();
                if (operation.IsRoot)
                    Activity.Current = null;
                using var activity = source.StartActivity(operation.SpanName, operation.ActivityKind,
                    parentContext: default, tags: ToPairs(operation.StartTags),
                    links: operation.LinkedTo.Map(context => new[] { new ActivityLink(context) }).IfNone([]));

                var result = await body.Try().Run().RunAsync(env);

                var end = SpanResult.Of(result, env.Token.IsCancellationRequested, ended);
                if (activity is not null)
                    Finish(activity, end);
                metrics.Record(operation, end, time.GetElapsedTime(started));
                return result;
            })
            .Bind(result => result.Match(IO.pure, IO.fail<A>));

    public IO<Unit> Event(string name, Tags tags) =>
        IO.lift(() =>
        {
            Activity.Current?.AddEvent(new ActivityEvent(name, tags: new ActivityTagsCollection(ToPairs(tags))));
            return unit;
        });

    public IO<Unit> Tag(Tags tags) =>
        IO.lift(() =>
        {
            if (Activity.Current is { } activity)
                foreach (var (name, value) in tags.Items)
                    activity.SetTag(name, value);
            return unit;
        });

    public IO<Unit> Count(Counter counter, Tags tags) =>
        IO.lift(() =>
        {
            metrics.Count(counter, tags);
            return unit;
        });

    public IO<Unit> Add(Counter counter, long amount, Tags tags) =>
        IO.lift(() =>
        {
            metrics.Add(counter, amount, tags);
            return unit;
        });

    /// <summary>The trace id of the current span, or 10 random hex characters outside any span.</summary>
    internal static string CurrentErrorId() =>
        Activity.Current is { TraceId: var traceId } && traceId != default
            ? traceId.ToHexString()
            : RandomNumberGenerator.GetHexString(10, true);

    private static void Finish(Activity activity, SpanEnd end)
    {
        activity.SetTag(TelemetryNames.Outcome, end.Outcome);
        foreach (var (name, value) in end.Tags.Items)
            activity.SetTag(name, value);
        if (!end.IsError)
            return;

        activity.SetStatus(ActivityStatusCode.Error);
        end.ErrorType.IfSome(type => activity.SetTag(TelemetryNames.ErrorType, type));
        end.Exception.IfSome(exception => activity.AddException(exception));
    }

    internal static IEnumerable<KeyValuePair<string, object?>> ToPairs(Tags tags) =>
        tags.Items.Select(tag => new KeyValuePair<string, object?>(tag.Name, tag.Value)).ToArray();
}

/// <summary>
///     Grimoire's instruments on its own <c>Meter</c>. Durations are in seconds. Guild, user and
///     channel ids never go on a metric: only bounded tags.
/// </summary>
public sealed class GrimoireMetrics : IDisposable
{
    private readonly Counter<long> _alerts;
    private readonly Counter<long> _attributionFailures;
    private readonly Counter<long> _bansRecorded;
    private readonly Histogram<double> _callDuration;
    private readonly Histogram<double> _commandDuration;
    private readonly Counter<long> _diagnosticsFindings;
    private readonly Counter<long> _diagnosticsFixWrites;
    private readonly Histogram<double> _eventDuration;
    private readonly Histogram<double> _interactionDuration;
    private readonly Counter<long> _guildIssues;
    private readonly Counter<long> _guildIssuesRechecked;
    private readonly Counter<long> _guildIssuesRecorded;
    private readonly Counter<long> _guildLogPosts;
    private readonly Counter<long> _guildLogSkipped;
    private readonly Counter<long> _lockTransitions;
    private readonly Counter<long> _moderationActions;
    private readonly Counter<long> _muteTransitions;
    private readonly Counter<long> _mutesRestored;
    private readonly Counter<long> _pluralKitQueueFull;
    private readonly Histogram<double> _pluralKitQueueWait;
    private readonly Counter<long> _retries;
    private readonly Counter<long> _settingsCleanup;
    private readonly Counter<long> _settingsScanExistence;
    private readonly Counter<long> _settingsStale;
    private readonly Counter<long> _spamCaught;
    private readonly Counter<long> _stepFailures;
    private readonly Counter<long> _threadLockEnforced;
    private readonly Counter<long> _retentionRows;
    private readonly Counter<long> _xpCompacted;
    private readonly Counter<long> _leaderboardNames;
    private readonly Counter<long> _xpAdjusted;
    private readonly Counter<long> _customCommandUses;
    private readonly Counter<long> _customCommandSaves;
    private readonly Counter<long> _settingsRuleChanges;
    private readonly Counter<long> _customCommandUsageCompacted;
    private readonly Counter<long> _usernameBackfill;
    private readonly Counter<long> _xpGains;
    private readonly Counter<long> _alertPosts;
    private readonly Counter<long> _guildIssuePosts;
    private readonly Counter<long> _gatewayGaps;
    private readonly Counter<long> _quickRemovals;
    private readonly Counter<long> _xpRewardResults;
    private readonly Counter<long> _userProfileCache;
    private readonly Counter<long> _workerItems;
    private readonly Histogram<double> _workerTickDuration;

    public GrimoireMetrics(string meterName = TelemetryNames.Source)
    {
        Meter = new Meter(meterName);
        var buckets = new InstrumentAdvice<double> { HistogramBucketBoundaries = TelemetryNames.DurationBuckets };
        this._commandDuration = Meter.CreateHistogram(TelemetryNames.CommandDuration, "s",
            "A command, from Discord's timestamp to the end of its reply", advice: buckets);
        this._interactionDuration = Meter.CreateHistogram(TelemetryNames.InteractionDuration, "s",
            "A button, menu or modal answered through InteractionRunner", advice: buckets);
        this._eventDuration = Meter.CreateHistogram(TelemetryNames.EventDuration, "s",
            "An event handler run through EventRunner", advice: buckets);
        this._workerTickDuration = Meter.CreateHistogram(TelemetryNames.WorkerTickDuration, "s",
            "One tick of a background worker", advice: buckets);
        this._callDuration = Meter.CreateHistogram(TelemetryNames.CallDuration, "s",
            "One call to a dependency, retries included", advice: buckets);
        this._pluralKitQueueWait = Meter.CreateHistogram(TelemetryNames.PluralKitQueueWait, "s",
            "How long a PluralKit lookup waited for the rate limiter", advice: buckets);
        this._retries = Meter.CreateCounter<long>(TelemetryNames.Retries, "{retry}",
            "A failed attempt that was retried");
        this._workerItems = Meter.CreateCounter<long>(TelemetryNames.WorkerItemsCounter, "{item}",
            "An item a worker attempted");
        this._guildLogSkipped = Meter.CreateCounter<long>(TelemetryNames.GuildLogSkipped, "{message}",
            "A guild log nobody would see, so it wasn't built");
        this._guildLogPosts = Meter.CreateCounter<long>(TelemetryNames.GuildLogPosts, "{message}",
            "A guild log post the publisher finished");
        this._guildIssues = Meter.CreateCounter<long>(TelemetryNames.GuildIssues, "{issue}",
            "A guild issue reported for a refused permission");
        this._pluralKitQueueFull = Meter.CreateCounter<long>(TelemetryNames.PluralKitQueueFull, "{lookup}",
            "A PluralKit lookup refused because the rate limiter's queue was full");
        this._alerts = Meter.CreateCounter<long>(TelemetryNames.Alerts, "{alert}", "An alert raised");
        this._settingsStale = Meter.CreateCounter<long>(TelemetryNames.SettingsStale, "{read}",
            "A settings read answered from fail-safe because the load failed");
        this._moderationActions = Meter.CreateCounter<long>(TelemetryNames.ModerationActions, "{action}",
            "A moderation action taken, tagged with what happened to its DM");
        this._bansRecorded = Meter.CreateCounter<long>(TelemetryNames.BansRecorded, "{ban}",
            "A ban recorded as a sin, by where its attribution came from");
        this._muteTransitions = Meter.CreateCounter<long>(TelemetryNames.MuteTransitions, "{mute}",
            "A mute changing state, tagged with the transition and what moved it");
        this._mutesRestored = Meter.CreateCounter<long>(TelemetryNames.MutesRestored, "{mute}",
            "A mute role given back to a member who left during the mute");
        this._lockTransitions = Meter.CreateCounter<long>(TelemetryNames.LockTransitions, "{lock}",
            "A channel or thread lock changing state, tagged with the transition, its kind and what moved it");
        this._threadLockEnforced = Meter.CreateCounter<long>(TelemetryNames.ThreadLockEnforced, "{item}",
            "A message or reaction removed from a locked thread, tagged with what and whose");
        this._spamCaught = Meter.CreateCounter<long>(TelemetryNames.SpamCaught, "{message}",
            "Spam caught by the spam filter, tagged with what was done about it");
        this._diagnosticsFindings = Meter.CreateCounter<long>(TelemetryNames.DiagnosticsFindings, "{finding}",
            "Problems /Diagnostics Check found, tagged with their module and kind");
        this._diagnosticsFixWrites = Meter.CreateCounter<long>(TelemetryNames.DiagnosticsFixWrites, "{write}",
            "An overwrite /Diagnostics Fix wrote or meant to, by what it's for and what became of it.");
        this._settingsCleanup = Meter.CreateCounter<long>(TelemetryNames.SettingsCleanup, "{setting}",
            "A setting removed because the channel, thread or role it named was deleted");
        this._guildIssuesRecorded = Meter.CreateCounter<long>(TelemetryNames.GuildIssuesRecorded, "{issue}",
            "A guild issue kept for its guild, or a record that failed");
        this._guildIssuesRechecked = Meter.CreateCounter<long>(TelemetryNames.GuildIssuesRechecked, "{issue}",
            "A recorded guild issue checked again by /Diagnostics Check or Fix, by whether it still holds");
        this._settingsScanExistence = Meter.CreateCounter<long>(TelemetryNames.SettingsScanExistence, "{lookup}",
            "A channel or role the settings scan looked up, by Discord's answer");
        this._stepFailures = Meter.CreateCounter<long>(TelemetryNames.StepFailures, "{step}",
            "A step of an event handler that failed, tagged with the handler, the step and the case");
        this._attributionFailures = Meter.CreateCounter<long>(TelemetryNames.AttributionFailures, "{read}",
            "An audit-log read for a deleted message that failed, tagged with the case");
        this._userProfileCache = Meter.CreateCounter<long>(TelemetryNames.UserProfileCache, "{lookup}",
            "A member update's lookup in the last-known profile cache, tagged hit or miss");
        this._retentionRows = Meter.CreateCounter<long>(TelemetryNames.RetentionRows, "{row}",
            "Rows the retention worker deleted, tagged with the table");
        this._alertPosts = Meter.CreateCounter<long>(TelemetryNames.AlertPosts, "{alert}",
            "An urgent alert the poster finished, tagged with what came of it");
        this._guildIssuePosts = Meter.CreateCounter<long>(TelemetryNames.GuildIssuePosts, "{issue}",
            "A guild issue reported, tagged with what came of its mod log post");
        this._gatewayGaps = Meter.CreateCounter<long>(TelemetryNames.GatewayGaps, "{gap}",
            "A minute or more without a frame from the Discord gateway, tagged with how it reconnected");
        this._quickRemovals = Meter.CreateCounter<long>(TelemetryNames.QuickRemovals, "{reaction}",
            "A reaction removed within the reaction removal window, posted or not");
        this._xpGains = Meter.CreateCounter<long>(TelemetryNames.XpGains, "{message}",
            "A message the XP step looked at, tagged with what came of it");
        this._xpRewardResults = Meter.CreateCounter<long>(TelemetryNames.XpRewardResults, "{reward}",
            "A due level reward, tagged with what came of giving it");
        this._xpCompacted = Meter.CreateCounter<long>(TelemetryNames.XpCompacted, "{item}",
            "XP ledger rows and members the compaction folded, tagged with the kind");
        this._leaderboardNames = Meter.CreateCounter<long>(TelemetryNames.LeaderboardNames, "{line}",
            "A leaderboard line, tagged with which stored names it showed");
        this._xpAdjusted = Meter.CreateCounter<long>(TelemetryNames.XpAdjusted, "{adjustment}",
            "An award or a reclaim of XP, tagged with the kind and whether a level was reached");
        this._usernameBackfill = Meter.CreateCounter<long>(TelemetryNames.UsernameBackfill, "{user}",
            "A user the username backfill asked Discord for, tagged with what came of it");
        this._customCommandUses = Meter.CreateCounter<long>(TelemetryNames.CustomCommandUses, "{use}",
            "A custom command named in a use, tagged with the trigger and what came of it");
        this._customCommandSaves = Meter.CreateCounter<long>(TelemetryNames.CustomCommandSaves, "{version}",
            "A saved custom command version, tagged with how it was saved");
        this._customCommandUsageCompacted = Meter.CreateCounter<long>(TelemetryNames.CustomCommandUsageCompacted,
            "{item}", "Custom command usage rows and keys the compaction folded, tagged with the kind");
        this._settingsRuleChanges = Meter.CreateCounter<long>(TelemetryNames.SettingsRuleChanges, "{change}",
            "A settings editor's menu choice that changed something, tagged with the editor and the action");
    }

    public Meter Meter { get; }

    public void Dispose() => Meter.Dispose();

    /// <summary>The metric a finished span records, by its kind. A command's comes from CommandHandler instead.</summary>
    internal void Record(Operation operation, SpanEnd end, TimeSpan elapsed)
    {
        var outcome = new KeyValuePair<string, object?>(TelemetryNames.Outcome, end.Outcome);
        switch (operation.Kind)
        {
            case OperationKind.Event:
                this._eventDuration.Record(elapsed.TotalSeconds, Tag(operation, TelemetryNames.Handler), outcome);
                break;
            case OperationKind.WorkerTick:
                this._workerTickDuration.Record(elapsed.TotalSeconds, Tag(operation, TelemetryNames.Worker), outcome);
                break;
            case OperationKind.WorkerItem:
                this._workerItems.Add(1, Tag(operation, TelemetryNames.Worker), outcome);
                break;
            case OperationKind.GuildLogPost:
                this._guildLogPosts.Add(1, Tag(operation, TelemetryNames.GuildLogType), outcome);
                break;
            case OperationKind.Interaction:
                this._interactionDuration.Record(elapsed.TotalSeconds,
                    Tag(operation, TelemetryNames.InteractionRoute), outcome);
                break;
            case OperationKind.Command or OperationKind.AlertPost or OperationKind.GuildIssue:
                break;
            default:
                this._callDuration.Record(elapsed.TotalSeconds,
                    new KeyValuePair<string, object?>(TelemetryNames.Dependency, operation.Dependency.OrNull()),
                    new KeyValuePair<string, object?>(TelemetryNames.OperationName, operation.Name),
                    outcome);
                break;
        }
    }

    internal void Count(Counter counter, Tags tags) => Add(counter, 1, tags);

    internal void Add(Counter counter, long amount, Tags tags)
    {
        var pairs = LiveTelemetryIO.ToPairs(tags).ToArray();
        var instrument = counter switch
        {
            Counter.Retries => this._retries,
            Counter.GuildLogSkipped => this._guildLogSkipped,
            Counter.GuildIssues => this._guildIssues,
            Counter.SettingsStale => this._settingsStale,
            Counter.ModerationActions => this._moderationActions,
            Counter.BansRecorded => this._bansRecorded,
            Counter.MuteTransitions => this._muteTransitions,
            Counter.MutesRestored => this._mutesRestored,
            Counter.LockTransitions => this._lockTransitions,
            Counter.ThreadLockEnforced => this._threadLockEnforced,
            Counter.SpamCaught => this._spamCaught,
            Counter.DiagnosticsFindings => this._diagnosticsFindings,
            Counter.DiagnosticsFixWrites => this._diagnosticsFixWrites,
            Counter.SettingsCleanup => this._settingsCleanup,
            Counter.GuildIssuesRecorded => this._guildIssuesRecorded,
            Counter.GuildIssuesRechecked => this._guildIssuesRechecked,
            Counter.SettingsScanExistence => this._settingsScanExistence,
            Counter.StepFailures => this._stepFailures,
            Counter.AttributionFailures => this._attributionFailures,
            Counter.UserProfileCache => this._userProfileCache,
            Counter.RetentionRows => this._retentionRows,
            Counter.XpGains => this._xpGains,
            Counter.XpRewardResults => this._xpRewardResults,
            Counter.XpCompacted => this._xpCompacted,
            Counter.LeaderboardNames => this._leaderboardNames,
            Counter.XpAdjusted => this._xpAdjusted,
            Counter.UsernameBackfill => this._usernameBackfill,
            Counter.CustomCommandUses => this._customCommandUses,
            Counter.CustomCommandSaves => this._customCommandSaves,
            Counter.CustomCommandUsageCompacted => this._customCommandUsageCompacted,
            Counter.SettingsRuleChanges => this._settingsRuleChanges,
            Counter.AlertPosts => this._alertPosts,
            Counter.GuildIssuePosts => this._guildIssuePosts,
            Counter.GatewayGaps => this._gatewayGaps,
            Counter.QuickRemovals => this._quickRemovals,
            _ => null
        };
        instrument?.Add(amount, pairs);
    }

    /// <summary>Every command, ported or not, from where DSharpPlus reports it finished.</summary>
    public void RecordCommand(string command, string invocation, string outcome, TimeSpan elapsed) =>
        this._commandDuration.Record(elapsed.TotalSeconds,
            new KeyValuePair<string, object?>(TelemetryNames.Command, command),
            new KeyValuePair<string, object?>(TelemetryNames.Invocation, invocation),
            new KeyValuePair<string, object?>(TelemetryNames.Outcome, outcome));

    public void RecordPluralKitQueueWait(TimeSpan wait) => this._pluralKitQueueWait.Record(wait.TotalSeconds);

    public void CountPluralKitQueueFull() => this._pluralKitQueueFull.Add(1);

    public void CountAlert(string severity, string type, bool dropped) =>
        this._alerts.Add(1,
            new KeyValuePair<string, object?>(TelemetryNames.AlertSeverity, severity),
            new KeyValuePair<string, object?>(TelemetryNames.AlertType, type),
            new KeyValuePair<string, object?>(TelemetryNames.AlertDropped, dropped));

    private static KeyValuePair<string, object?> Tag(Operation operation, string name) =>
        new(name, operation.Tags.Find(name).OrNull());
}
