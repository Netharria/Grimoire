// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Grimoire.Features.Shared.Alerts;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Telemetry;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using Microsoft.Extensions.Logging.Abstractions;

namespace Grimoire.UnitTests.Features.Alerts;

public sealed class WarningBatchTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);

    private static WarningBatch Add(WarningBatch batch, Alert alert, DateTimeOffset? at = null) =>
        batch.Add(alert, at ?? _now).Batch;

    [Fact]
    public void Repeats_of_one_key_merge_counts_times_and_guilds()
    {
        var batch = Add(
            Add(WarningBatch.Empty, AlertTestHelpers.Warning(guild: 1)),
            AlertTestHelpers.Warning(guild: 2),
            _now.AddSeconds(5)
        );

        var warning = batch.Pending.Values.ShouldHaveSingleItem();
        warning.Count.Value.ShouldBe(2);
        warning.FirstSeen.ShouldBe(_now);
        warning.LastSeen.ShouldBe(_now.AddSeconds(5));
        warning.Guilds.ShouldBe([new GuildId(1), new GuildId(2)]);
    }

    [Fact]
    public void Different_keys_stay_apart() =>
        Add(
            Add(WarningBatch.Empty, AlertTestHelpers.Warning(discriminator: "a")),
            AlertTestHelpers.Warning(discriminator: "b")
        )
            .Pending.Count.ShouldBe(2);

    [Fact]
    public void The_201st_kind_is_dropped_but_a_known_kind_still_merges()
    {
        var full = Enumerable
            .Range(0, WarningBatch.MaxKinds)
            .Aggregate(WarningBatch.Empty, (batch, i) =>
                Add(batch, AlertTestHelpers.Warning(discriminator: $"{i}"))
            );

        full.Add(AlertTestHelpers.Warning(discriminator: "new"), _now).Kept.ShouldBeFalse();
        var (merged, kept) = full.Add(AlertTestHelpers.Warning(discriminator: "0"), _now);
        kept.ShouldBeTrue();
        merged.Pending.Count.ShouldBe(WarningBatch.MaxKinds);
    }

    [Fact]
    public void The_sample_is_cut_to_1000_characters_and_the_first_one_is_kept()
    {
        var batch = Add(
            WarningBatch.Empty,
            AlertTestHelpers.Warning() with
            {
                Message = new string('x', 1500),
            }
        );
        batch = Add(batch, AlertTestHelpers.Warning() with { Message = "later" });

        batch
            .Pending.Values.ShouldHaveSingleItem()
            .Sample.ShouldBe(new string('x', PendingWarning.MaxSampleLength));
    }

    [Fact]
    public void Restored_warnings_merge_ahead_of_what_arrived_and_may_pass_the_cap()
    {
        var arrived = Enumerable
            .Range(0, WarningBatch.MaxKinds)
            .Aggregate(WarningBatch.Empty, (batch, i) =>
                Add(batch, AlertTestHelpers.Warning(discriminator: $"{i}"))
            );
        var failed = Add(
            Add(WarningBatch.Empty, AlertTestHelpers.Warning(discriminator: "0", guild: 9)),
            AlertTestHelpers.Warning(discriminator: "lost")
        );

        var restored = arrived.Restore(failed.Pending.Values.ToSeq());

        restored.Pending.Count.ShouldBe(WarningBatch.MaxKinds + 1);
        var zero = restored.Pending.Values.Single(warning => warning.Discriminator == Some("0"));
        zero.Count.Value.ShouldBe(2);
        zero.Guilds.ShouldBe([new GuildId(9), new GuildId(1)]);
    }

    public static TheoryData<string> MergeCaseNames() =>
        new(AlertTestHelpers.MergeCases.Select(test => test.Name));

    /// <summary>The same table checks <c>AlertSql.Add</c>.</summary>
    [Theory]
    [MemberData(nameof(MergeCaseNames))]
    public void Merge_follows_the_shared_rules(string name)
    {
        var test = AlertTestHelpers.MergeCases.Single(merge => merge.Name == name);

        test.Stored.Merge(test.Arriving).ShouldBe(test.Merged);
    }

    [Fact]
    public async Task The_live_capability_batches_warnings_and_drains_them_once()
    {
        var alerts = new LiveAlertIO(
            new ManualTimeProvider(_now),
            NullLogger<LiveAlertIO>.Instance
        );
        using var linked = LinkedEnvIO.To(TestContext.Current.CancellationToken);

        await alerts.Send(AlertTestHelpers.Warning()).RunAsync(linked.Env);
        await alerts.Send(AlertTestHelpers.Warning()).RunAsync(linked.Env);

        (await alerts.Drain.RunAsync(linked.Env)).ShouldHaveSingleItem().Count.Value.ShouldBe(2);
        (await alerts.Drain.RunAsync(linked.Env)).ShouldBeEmpty();
        alerts.Urgent.Count.ShouldBe(0);
    }

    [Fact]
    public async Task Urgent_alerts_skip_the_batch_and_a_full_queue_drops_them()
    {
        var alerts = new LiveAlertIO(
            new ManualTimeProvider(_now),
            NullLogger<LiveAlertIO>.Instance
        );
        using var linked = LinkedEnvIO.To(TestContext.Current.CancellationToken);

        for (var i = 0; i < LiveAlertIO.QueueCapacity + 3; i++)
            await alerts.Send(AlertTestHelpers.Urgent(discriminator: $"{i}")).RunAsync(linked.Env);

        alerts.Urgent.Count.ShouldBe(LiveAlertIO.QueueCapacity);
        alerts.BatchedKinds.ShouldBe(0);
    }

    [Fact]
    public void A_new_kind_is_kept() =>
        WarningBatch.Empty.Add(AlertTestHelpers.Warning(), _now).Kept.ShouldBeTrue();

    [Fact]
    public void A_long_discriminator_is_cut_to_100_characters() =>
        Add(WarningBatch.Empty, AlertTestHelpers.Warning(discriminator: new string('d', 150)))
            .Pending.Values.ShouldHaveSingleItem()
            .Discriminator.ShouldBe(Some(new string('d', PendingWarning.MaxDiscriminatorLength)));

    [Fact]
    public void A_short_sample_and_discriminator_are_kept_whole()
    {
        var warning = Add(
            WarningBatch.Empty,
            AlertTestHelpers.Warning(discriminator: "short") with
            {
                Message = "m",
            }
        )
            .Pending.Values.ShouldHaveSingleItem();

        (warning.Discriminator, warning.Sample).ShouldBe((Some("short"), "m"));
    }

    [Fact]
    public async Task The_live_capability_logs_and_counts_a_dropped_warning()
    {
        var logger = new RecordingLogger<LiveAlertIO>();
        using var metrics = new MeasuredAlerts();
        var alerts = new LiveAlertIO(new ManualTimeProvider(_now), logger, metrics.Metrics);
        using var linked = LinkedEnvIO.To(TestContext.Current.CancellationToken);

        foreach (var i in Enumerable.Range(0, WarningBatch.MaxKinds + 1))
            await alerts.Send(AlertTestHelpers.Warning(discriminator: $"{i}")).RunAsync(linked.Env);

        logger
            .Entries.ShouldHaveSingleItem()
            .Message.ShouldBe("Dropped warning SlowCommand: the batch holds 200 kinds");
        metrics.Dropped.ShouldBe([
            false,
            .. Enumerable.Repeat(false, WarningBatch.MaxKinds - 1),
            true,
        ]);
    }

    [Fact]
    public async Task The_live_capability_logs_a_dropped_urgent_alert_only()
    {
        var logger = new RecordingLogger<LiveAlertIO>();
        var alerts = new LiveAlertIO(new ManualTimeProvider(_now), logger);
        using var linked = LinkedEnvIO.To(TestContext.Current.CancellationToken);

        foreach (var i in Enumerable.Range(0, LiveAlertIO.QueueCapacity + 1))
            await alerts.Send(AlertTestHelpers.Urgent(discriminator: $"{i}")).RunAsync(linked.Env);

        logger
            .Entries.ShouldHaveSingleItem()
            .Message.ShouldBe("Dropped urgent alert UnhandledException: the queue is full");
    }

    [Fact]
    public async Task The_live_capability_takes_back_a_failed_batch()
    {
        var alerts = new LiveAlertIO(
            new ManualTimeProvider(_now),
            NullLogger<LiveAlertIO>.Instance
        );
        using var linked = LinkedEnvIO.To(TestContext.Current.CancellationToken);
        var failed = AlertTestHelpers.Pending(2, _now, _now, 1);

        await alerts.Restore([failed]).RunAsync(linked.Env);

        (await alerts.Drain.RunAsync(linked.Env)).ShouldBe([failed]);
    }
}

/// <summary>The alert counter of a <see cref="GrimoireMetrics" /> on a meter of its own, by its dropped tag.</summary>
internal sealed class MeasuredAlerts : IDisposable
{
    private readonly ConcurrentQueue<bool> _dropped = new();
    private readonly MeterListener _listener = new();
    private readonly string _name = $"Grimoire.Tests.{Guid.NewGuid():N}";

    public MeasuredAlerts()
    {
        this.Metrics = new GrimoireMetrics(this._name);
        this._listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == this._name && instrument.Name == TelemetryNames.Alerts)
                listener.EnableMeasurementEvents(instrument);
        };
        this._listener.SetMeasurementEventCallback<long>(
            (_, _, tags, _) =>
            {
                foreach (var tag in tags)
                    if (tag.Key == TelemetryNames.AlertDropped)
                        this._dropped.Enqueue((bool)tag.Value!);
            }
        );
        this._listener.Start();
    }

    public GrimoireMetrics Metrics { get; }

    public IReadOnlyList<bool> Dropped => [.. this._dropped];

    public void Dispose()
    {
        this._listener.Dispose();
        this.Metrics.Dispose();
    }
}
