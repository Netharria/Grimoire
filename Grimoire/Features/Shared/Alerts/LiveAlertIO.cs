// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Threading.Channels;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Telemetry;
using LanguageExt;
using Microsoft.Extensions.Logging;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Shared.Alerts;

/// <summary>
///     Raises alerts: a warning joins the batch at once; an urgent alert waits in a queue of 256 for the poster. Never
///     fails or waits; a dropped alert is logged and counted.
/// </summary>
public sealed partial class LiveAlertIO(
    TimeProvider timeProvider,
    ILogger<LiveAlertIO> logger,
    GrimoireMetrics? metrics = null
) : IAlertIO, IWarningsIO
{
    public const int QueueCapacity = 256;

    private readonly Atom<WarningBatch> _batch = Atom(WarningBatch.Empty);

    private readonly Channel<Alert> _urgent = Channel.CreateBounded<Alert>(
        new BoundedChannelOptions(QueueCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
        }
    );

    /// <summary>The urgent alerts waiting to be posted.</summary>
    internal ChannelReader<Alert> Urgent => this._urgent.Reader;

    /// <summary>How many kinds of warning the batch holds.</summary>
    internal int BatchedKinds => this._batch.Value.Pending.Count;

    public IO<Unit> Send(Alert alert) =>
        IO.lift(() =>
        {
            var kept = alert.Severity switch
            {
                AlertSeverity.Warning => this.AddWarning(alert),
                AlertSeverity.Urgent => this.QueueUrgent(alert),
                _ => throw new UnreachableException($"Unhandled alert severity {alert.Severity}."),
            };
            metrics?.CountAlert(alert.Severity.ToString(), alert.Type.ToString(), !kept);
            return unit;
        });

    public IO<Seq<PendingWarning>> Drain =>
        IO.lift(() =>
        {
            var drained = WarningBatch.Empty;
            this._batch.Swap(batch =>
            {
                drained = batch;
                return WarningBatch.Empty;
            });
            return drained.Pending.Values.ToSeq();
        });

    public IO<Unit> Restore(Seq<PendingWarning> failed) =>
        IO.lift(() =>
        {
            this._batch.Swap(batch => batch.Restore(failed));
            return unit;
        });

    /// <summary>Rejects further urgent alerts; the poster's loop ends once the queue is empty.</summary>
    internal void Complete() => this._urgent.Writer.TryComplete();

    private bool AddWarning(Alert alert)
    {
        var now = timeProvider.GetUtcNow();
        var kept = true;
        this._batch.Swap(batch =>
        {
            (var next, kept) = batch.Add(alert, now);
            return next;
        });
        if (!kept)
            LogWarningDropped(logger, alert.Type, WarningBatch.MaxKinds);
        return kept;
    }

    private bool QueueUrgent(Alert alert)
    {
        var queued = this._urgent.Writer.TryWrite(alert);
        if (!queued)
            LogUrgentDropped(logger, alert.Type);
        return queued;
    }

    [LoggerMessage(
        LogLevel.Warning,
        "Dropped warning {AlertType}: the batch holds {MaxKinds} kinds"
    )]
    private static partial void LogWarningDropped(
        ILogger logger,
        AlertType alertType,
        int maxKinds
    );

    [LoggerMessage(LogLevel.Warning, "Dropped urgent alert {AlertType}: the queue is full")]
    private static partial void LogUrgentDropped(ILogger logger, AlertType alertType);
}
