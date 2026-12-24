// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Grimoire.Domain;
using Grimoire.Functional.Telemetry;

namespace Grimoire.UnitTests.Functional.Telemetry;

/// <summary>
///     Each instrument of a <see cref="GrimoireMetrics" /> on a meter of its own: its name, unit and description, and
///     the tags each recording carries.
/// </summary>
public sealed class GrimoireMetricsTests : IDisposable
{
    private readonly MeterListener _listener = new();
    private readonly ConcurrentQueue<(
        string Instrument,
        double Value,
        Dictionary<string, object?> Tags
    )> _measured = new();
    private readonly GrimoireMetrics _metrics;
    private readonly string _name = $"Grimoire.Tests.{Guid.NewGuid():N}";
    private readonly ConcurrentDictionary<string, (string? Unit, string? Description)> _published =
        new();

    public GrimoireMetricsTests()
    {
        this._metrics = new GrimoireMetrics(this._name);
        this._listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name != this._name)
                return;
            this._published[instrument.Name] = (instrument.Unit, instrument.Description);
            listener.EnableMeasurementEvents(instrument);
        };
        this._listener.SetMeasurementEventCallback<double>(
            (instrument, value, tags, _) => this.Measured(instrument, value, tags)
        );
        this._listener.SetMeasurementEventCallback<long>(
            (instrument, value, tags, _) => this.Measured(instrument, value, tags)
        );
        this._listener.Start();
    }

    private static SpanEnd Ok => new("ok", false, Tags.Empty, None, None);

    public void Dispose()
    {
        this._listener.Dispose();
        this._metrics.Dispose();
    }

    [Fact]
    public void Every_instrument_has_its_name_unit_and_description() =>
        this
            ._published.ToDictionary()
            .ShouldBe(
                new Dictionary<string, (string? Unit, string? Description)>
                {
                    [TelemetryNames.CommandDuration] = (
                        "s",
                        "A command, from Discord's timestamp to the end of its reply"
                    ),
                    [TelemetryNames.InteractionDuration] = (
                        "s",
                        "A button, menu or modal answered through InteractionRunner"
                    ),
                    [TelemetryNames.EventDuration] = (
                        "s",
                        "An event handler run through EventRunner"
                    ),
                    [TelemetryNames.WorkerTickDuration] = ("s", "One tick of a background worker"),
                    [TelemetryNames.CallDuration] = (
                        "s",
                        "One call to a dependency, retries included"
                    ),
                    [TelemetryNames.PluralKitQueueWait] = (
                        "s",
                        "How long a PluralKit lookup waited for the rate limiter"
                    ),
                    [TelemetryNames.Retries] = ("{retry}", "A failed attempt that was retried"),
                    [TelemetryNames.WorkerItemsCounter] = ("{item}", "An item a worker attempted"),
                    [TelemetryNames.GuildLogSkipped] = (
                        "{message}",
                        "A guild log nobody would see, so it wasn't built"
                    ),
                    [TelemetryNames.GuildLogPosts] = (
                        "{message}",
                        "A guild log post the publisher finished"
                    ),
                    [TelemetryNames.GuildIssues] = (
                        "{issue}",
                        "A guild issue reported for a refused permission"
                    ),
                    [TelemetryNames.PluralKitQueueFull] = (
                        "{lookup}",
                        "A PluralKit lookup refused because the rate limiter's queue was full"
                    ),
                    [TelemetryNames.Alerts] = ("{alert}", "An alert raised"),
                    [TelemetryNames.SettingsStale] = (
                        "{read}",
                        "A settings read answered from fail-safe because the load failed"
                    ),
                    [TelemetryNames.ModerationActions] = (
                        "{action}",
                        "A moderation action taken, tagged with what happened to its DM"
                    ),
                    [TelemetryNames.BansRecorded] = (
                        "{ban}",
                        "A ban recorded as a sin, by where its attribution came from"
                    ),
                    [TelemetryNames.MuteTransitions] = (
                        "{mute}",
                        "A mute changing state, tagged with the transition and what moved it"
                    ),
                    [TelemetryNames.MutesRestored] = (
                        "{mute}",
                        "A mute role given back to a member who left during the mute"
                    ),
                    [TelemetryNames.LockTransitions] = (
                        "{lock}",
                        "A channel or thread lock changing state, tagged with the transition, its kind and what moved it"
                    ),
                    [TelemetryNames.ThreadLockEnforced] = (
                        "{item}",
                        "A message or reaction removed from a locked thread, tagged with what and whose"
                    ),
                    [TelemetryNames.SpamCaught] = (
                        "{message}",
                        "Spam caught by the spam filter, tagged with what was done about it"
                    ),
                    [TelemetryNames.DiagnosticsFindings] = (
                        "{finding}",
                        "Problems /Diagnostics Check found, tagged with their module and kind"
                    ),
                    [TelemetryNames.DiagnosticsFixWrites] = (
                        "{write}",
                        "An overwrite /Diagnostics Fix wrote or meant to, by what it's for and what became of it."
                    ),
                    [TelemetryNames.SettingsCleanup] = (
                        "{setting}",
                        "A setting removed because the channel, thread or role it named was deleted"
                    ),
                    [TelemetryNames.GuildIssuesRecorded] = (
                        "{issue}",
                        "A guild issue kept for its guild, or a record that failed"
                    ),
                    [TelemetryNames.GuildIssuesRechecked] = (
                        "{issue}",
                        "A recorded guild issue checked again by /Diagnostics Check or Fix, by whether it still holds"
                    ),
                    [TelemetryNames.SettingsScanExistence] = (
                        "{lookup}",
                        "A channel or role the settings scan looked up, by Discord's answer"
                    ),
                    [TelemetryNames.StepFailures] = (
                        "{step}",
                        "A step of an event handler that failed, tagged with the handler, the step and the case"
                    ),
                    [TelemetryNames.AttributionFailures] = (
                        "{read}",
                        "An audit-log read for a deleted message that failed, tagged with the case"
                    ),
                    [TelemetryNames.UserProfileCache] = (
                        "{lookup}",
                        "A member update's lookup in the last-known profile cache, tagged hit or miss"
                    ),
                    [TelemetryNames.RetentionRows] = (
                        "{row}",
                        "Rows the retention worker deleted, tagged with the table"
                    ),
                    [TelemetryNames.AlertPosts] = (
                        "{alert}",
                        "An urgent alert the poster finished, tagged with what came of it"
                    ),
                    [TelemetryNames.GuildIssuePosts] = (
                        "{issue}",
                        "A guild issue reported, tagged with what came of its mod log post"
                    ),
                    [TelemetryNames.GatewayGaps] = (
                        "{gap}",
                        "A minute or more without a frame from the Discord gateway, tagged with how it reconnected"
                    ),
                    [TelemetryNames.SettingsReads] = (
                        "{read}",
                        "A settings read, by document and whether the cache had it"
                    ),
                    [TelemetryNames.MessagesSkipped] = (
                        "{message}",
                        "A guild message no step acts on, skipped before any work"
                    ),
                    [TelemetryNames.QuickRemovals] = (
                        "{reaction}",
                        "A reaction removed within the reaction removal window, posted or not"
                    ),
                    [TelemetryNames.XpGains] = (
                        "{message}",
                        "A message the XP step looked at, tagged with what came of it"
                    ),
                    [TelemetryNames.XpRewardResults] = (
                        "{reward}",
                        "A due level reward, tagged with what came of giving it"
                    ),
                    [TelemetryNames.XpCompacted] = (
                        "{item}",
                        "XP ledger rows and members the compaction folded, tagged with the kind"
                    ),
                    [TelemetryNames.LeaderboardNames] = (
                        "{line}",
                        "A leaderboard line, tagged with which stored names it showed"
                    ),
                    [TelemetryNames.XpAdjusted] = (
                        "{adjustment}",
                        "An award or a reclaim of XP, tagged with the kind and whether a level was reached"
                    ),
                    [TelemetryNames.UsernameBackfill] = (
                        "{user}",
                        "A user the username backfill asked Discord for, tagged with what came of it"
                    ),
                    [TelemetryNames.CustomCommandUses] = (
                        "{use}",
                        "A custom command named in a use, tagged with the trigger and what came of it"
                    ),
                    [TelemetryNames.CustomCommandSaves] = (
                        "{version}",
                        "A saved custom command version, tagged with how it was saved"
                    ),
                    [TelemetryNames.CustomCommandUsageCompacted] = (
                        "{item}",
                        "Custom command usage rows and keys the compaction folded, tagged with the kind"
                    ),
                    [TelemetryNames.SettingsRuleChanges] = (
                        "{change}",
                        "A settings editor's menu choice that changed something, tagged with the editor and the action"
                    ),
                },
                ignoreOrder: true
            );

    [Theory]
    [InlineData(Counter.Retries, TelemetryNames.Retries)]
    [InlineData(Counter.GuildLogSkipped, TelemetryNames.GuildLogSkipped)]
    [InlineData(Counter.GuildIssues, TelemetryNames.GuildIssues)]
    [InlineData(Counter.SettingsStale, TelemetryNames.SettingsStale)]
    [InlineData(Counter.SettingsReads, TelemetryNames.SettingsReads)]
    [InlineData(Counter.ModerationActions, TelemetryNames.ModerationActions)]
    [InlineData(Counter.BansRecorded, TelemetryNames.BansRecorded)]
    [InlineData(Counter.MuteTransitions, TelemetryNames.MuteTransitions)]
    [InlineData(Counter.MutesRestored, TelemetryNames.MutesRestored)]
    [InlineData(Counter.LockTransitions, TelemetryNames.LockTransitions)]
    [InlineData(Counter.ThreadLockEnforced, TelemetryNames.ThreadLockEnforced)]
    [InlineData(Counter.SpamCaught, TelemetryNames.SpamCaught)]
    [InlineData(Counter.DiagnosticsFindings, TelemetryNames.DiagnosticsFindings)]
    [InlineData(Counter.DiagnosticsFixWrites, TelemetryNames.DiagnosticsFixWrites)]
    [InlineData(Counter.SettingsCleanup, TelemetryNames.SettingsCleanup)]
    [InlineData(Counter.GuildIssuesRecorded, TelemetryNames.GuildIssuesRecorded)]
    [InlineData(Counter.GuildIssuesRechecked, TelemetryNames.GuildIssuesRechecked)]
    [InlineData(Counter.SettingsScanExistence, TelemetryNames.SettingsScanExistence)]
    [InlineData(Counter.StepFailures, TelemetryNames.StepFailures)]
    [InlineData(Counter.AttributionFailures, TelemetryNames.AttributionFailures)]
    [InlineData(Counter.UserProfileCache, TelemetryNames.UserProfileCache)]
    [InlineData(Counter.RetentionRows, TelemetryNames.RetentionRows)]
    [InlineData(Counter.XpGains, TelemetryNames.XpGains)]
    [InlineData(Counter.XpRewardResults, TelemetryNames.XpRewardResults)]
    [InlineData(Counter.XpCompacted, TelemetryNames.XpCompacted)]
    [InlineData(Counter.LeaderboardNames, TelemetryNames.LeaderboardNames)]
    [InlineData(Counter.XpAdjusted, TelemetryNames.XpAdjusted)]
    [InlineData(Counter.UsernameBackfill, TelemetryNames.UsernameBackfill)]
    [InlineData(Counter.CustomCommandUses, TelemetryNames.CustomCommandUses)]
    [InlineData(Counter.CustomCommandSaves, TelemetryNames.CustomCommandSaves)]
    [InlineData(Counter.CustomCommandUsageCompacted, TelemetryNames.CustomCommandUsageCompacted)]
    [InlineData(Counter.SettingsRuleChanges, TelemetryNames.SettingsRuleChanges)]
    [InlineData(Counter.AlertPosts, TelemetryNames.AlertPosts)]
    [InlineData(Counter.GuildIssuePosts, TelemetryNames.GuildIssuePosts)]
    [InlineData(Counter.GatewayGaps, TelemetryNames.GatewayGaps)]
    [InlineData(Counter.QuickRemovals, TelemetryNames.QuickRemovals)]
    [InlineData(Counter.MessagesSkipped, TelemetryNames.MessagesSkipped)]
    public void Each_counter_adds_to_its_own_instrument_with_its_tags(
        Counter counter,
        string instrument
    )
    {
        this._metrics.Add(counter, 3, Tags.Of(("grimoire.test", "yes")));

        var measured = this._measured.ShouldHaveSingleItem();
        measured.Instrument.ShouldBe(instrument);
        measured.Value.ShouldBe(3);
        measured.Tags.ShouldBe(new Dictionary<string, object?> { ["grimoire.test"] = "yes" });
    }

    [Fact]
    public void Count_adds_one()
    {
        this._metrics.Count(Counter.Retries, Tags.Empty);

        this._measured.ShouldHaveSingleItem().Value.ShouldBe(1);
    }

    [Fact]
    public void An_event_records_its_duration_by_handler_and_outcome() =>
        this.Recorded(Operation.Event("LogEdit", None))
            .ShouldMeasure(
                TelemetryNames.EventDuration,
                2,
                new Dictionary<string, object?>
                {
                    [TelemetryNames.Handler] = "LogEdit",
                    [TelemetryNames.Outcome] = "ok",
                }
            );

    [Fact]
    public void A_worker_tick_records_its_duration_by_worker_and_outcome() =>
        this.Recorded(Operation.WorkerTick("MuteProcessor"))
            .ShouldMeasure(
                TelemetryNames.WorkerTickDuration,
                2,
                new Dictionary<string, object?>
                {
                    [TelemetryNames.Worker] = "MuteProcessor",
                    [TelemetryNames.Outcome] = "ok",
                }
            );

    [Fact]
    public void A_worker_item_counts_one_by_worker_and_outcome() =>
        this.Recorded(Operation.WorkerItem("MuteProcessor", "12"))
            .ShouldMeasure(
                TelemetryNames.WorkerItemsCounter,
                1,
                new Dictionary<string, object?>
                {
                    [TelemetryNames.Worker] = "MuteProcessor",
                    [TelemetryNames.Outcome] = "ok",
                }
            );

    [Fact]
    public void A_guild_log_post_counts_one_by_type_and_outcome() =>
        this.Recorded(Operation.GuildLogPost(new GuildId(10), "edit"))
            .ShouldMeasure(
                TelemetryNames.GuildLogPosts,
                1,
                new Dictionary<string, object?>
                {
                    [TelemetryNames.GuildLogType] = "edit",
                    [TelemetryNames.Outcome] = "ok",
                }
            );

    [Fact]
    public void An_interaction_records_its_duration_by_route_and_outcome() =>
        this.Recorded(Operation.Interaction("editor save", None, TimeSpan.Zero))
            .ShouldMeasure(
                TelemetryNames.InteractionDuration,
                2,
                new Dictionary<string, object?>
                {
                    [TelemetryNames.InteractionRoute] = "editor save",
                    [TelemetryNames.Outcome] = "ok",
                }
            );

    [Fact]
    public void A_call_records_its_duration_by_dependency_operation_and_outcome() =>
        this.Recorded(Operation.Discord("Discord.GetGuild"))
            .ShouldMeasure(
                TelemetryNames.CallDuration,
                2,
                new Dictionary<string, object?>
                {
                    [TelemetryNames.Dependency] = "discord",
                    [TelemetryNames.OperationName] = "Discord.GetGuild",
                    [TelemetryNames.Outcome] = "ok",
                }
            );

    [Fact]
    public void Commands_alert_posts_and_guild_issues_record_nothing_from_their_span()
    {
        this._metrics.Record(Operation.AlertPost("gateway"), Ok, TimeSpan.FromSeconds(2));
        this._metrics.Record(
            Operation.GuildIssue(new GuildId(10), "code"),
            Ok,
            TimeSpan.FromSeconds(2)
        );

        this._measured.ShouldBeEmpty();
    }

    [Fact]
    public void A_command_records_its_duration_by_command_invocation_and_outcome()
    {
        this._metrics.RecordCommand("warn", "slash", "ok", TimeSpan.FromSeconds(2));

        this._measured.ShouldHaveSingleItem()
            .ShouldMeasure(
                TelemetryNames.CommandDuration,
                2,
                new Dictionary<string, object?>
                {
                    [TelemetryNames.Command] = "warn",
                    [TelemetryNames.Invocation] = "slash",
                    [TelemetryNames.Outcome] = "ok",
                }
            );
    }

    [Fact]
    public void An_alert_counts_one_by_severity_type_and_whether_it_was_dropped()
    {
        this._metrics.CountAlert("urgent", "gateway", true);

        this._measured.ShouldHaveSingleItem()
            .ShouldMeasure(
                TelemetryNames.Alerts,
                1,
                new Dictionary<string, object?>
                {
                    [TelemetryNames.AlertSeverity] = "urgent",
                    [TelemetryNames.AlertType] = "gateway",
                    [TelemetryNames.AlertDropped] = true,
                }
            );
    }

    [Fact]
    public void A_pluralkit_wait_and_a_full_queue_go_on_their_own_instruments()
    {
        this._metrics.RecordPluralKitQueueWait(TimeSpan.FromSeconds(3));
        this._metrics.CountPluralKitQueueFull();

        this._measured.Select(m => (m.Instrument, m.Value))
            .ShouldBe([
                (TelemetryNames.PluralKitQueueWait, 3),
                (TelemetryNames.PluralKitQueueFull, 1),
            ]);
    }

    private (string Instrument, double Value, Dictionary<string, object?> Tags) Recorded(
        Operation operation
    )
    {
        this._metrics.Record(operation, Ok, TimeSpan.FromSeconds(2));
        return this._measured.ShouldHaveSingleItem();
    }

    private void Measured(
        Instrument instrument,
        double value,
        ReadOnlySpan<KeyValuePair<string, object?>> tags
    ) =>
        this._measured.Enqueue(
            (instrument.Name, value, tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value))
        );
}
