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
using LanguageExt.Traits;
using Microsoft.Extensions.Logging;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Shared.Alerts;

/// <summary>
///     The warnings of one key since the last flush: counts added, the first and last times, the first sample, and up
///     to 20 guilds in the order they were first seen.
/// </summary>
public sealed record PendingWarning(
    AlertKey Key,
    AlertType Type,
    Option<string> Discriminator,
    Option<ExceptionTypeName> ExceptionType,
    string Sample,
    OccurrenceCount Count,
    DateTimeOffset FirstSeen,
    DateTimeOffset LastSeen,
    Seq<GuildId> Guilds)
{
    public const int MaxGuilds = 20;
    public const int MaxSampleLength = 1000;
    public const int MaxDiscriminatorLength = 100;

    [Pure]
    public static PendingWarning From(Alert alert, DateTimeOffset now) => new(
        alert.Key,
        alert.Type,
        alert.Discriminator.Map(discriminator => discriminator.Length > MaxDiscriminatorLength
            ? discriminator[..MaxDiscriminatorLength]
            : discriminator),
        alert.Exception.Map(ExceptionTypeName.Of),
        alert.Message.Length > MaxSampleLength ? alert.Message[..MaxSampleLength] : alert.Message,
        OccurrenceCount.One,
        now,
        now,
        alert.Guild.ToSeq());

    /// <summary>Counts add, the earlier first time and later last time win, this sample is kept, guilds join.</summary>
    [Pure]
    public PendingWarning Merge(PendingWarning other) => this with
    {
        Count = Count + other.Count,
        FirstSeen = FirstSeen < other.FirstSeen ? FirstSeen : other.FirstSeen,
        LastSeen = LastSeen > other.LastSeen ? LastSeen : other.LastSeen,
        Guilds = MergeGuilds(Guilds, other.Guilds)
    };

    /// <summary>The first list's guilds, then the second's new ones, up to 20.</summary>
    [Pure]
    public static Seq<GuildId> MergeGuilds(Seq<GuildId> first, Seq<GuildId> second) =>
        (first + second).Distinct().Take(MaxGuilds).ToSeq();
}

/// <summary>The warnings raised since the last flush, at most 200 kinds. Immutable.</summary>
public sealed record WarningBatch(HashMap<AlertKey, PendingWarning> Pending)
{
    public const int MaxKinds = 200;

    public static WarningBatch Empty { get; } = new(HashMap<AlertKey, PendingWarning>());

    public bool IsEmpty => Pending.IsEmpty;

    /// <summary>
    ///     The batch with the warning merged in, and whether it was kept: a known key always merges; a new key is
    ///     dropped once the batch holds 200 kinds.
    /// </summary>
    [Pure]
    public (WarningBatch Batch, bool Kept) Add(Alert alert, DateTimeOffset now)
    {
        var incoming = PendingWarning.From(alert, now);
        return Pending.Find(incoming.Key).Match(
            existing => (new WarningBatch(Pending.SetItem(incoming.Key, existing.Merge(incoming))), true),
            () => Pending.Count >= MaxKinds
                ? (this, false)
                : (new WarningBatch(Pending.Add(incoming.Key, incoming)), true));
    }

    /// <summary>
    ///     The batch with warnings that failed to flush merged back in, ahead of what arrived since. It may hold more
    ///     than 200 kinds until the next drain.
    /// </summary>
    [Pure]
    public WarningBatch Restore(Seq<PendingWarning> failed) =>
        new(failed.Fold(Pending, (pending, warning) => pending.AddOrUpdate(warning.Key,
            arrived => warning.Merge(arrived),
            warning)));
}

/// <summary>The batched warnings, for the worker that writes them.</summary>
public interface IWarningsIO
{
    /// <summary>Every batched warning; the batch is empty after.</summary>
    IO<Seq<PendingWarning>> Drain { get; }

    /// <summary>Puts back warnings that failed to flush.</summary>
    IO<Unit> Restore(Seq<PendingWarning> failed);
}

/// <summary>The batched warnings, as effects.</summary>
public static class Warnings<RT> where RT : Has<Eff<RT>, IWarningsIO>
{
    private static Eff<RT, IWarningsIO> Trait => Has<Eff<RT>, RT, IWarningsIO>.ask.As();

    public static Eff<RT, Seq<PendingWarning>> Drain => Trait.Bind(warnings => warnings.Drain);

    public static Eff<RT, Unit> Restore(Seq<PendingWarning> failed) =>
        Trait.Bind(warnings => warnings.Restore(failed));
}

/// <summary>
///     Raises alerts: a warning joins the batch at once; an urgent alert waits in a queue of 256 for the poster. Never
///     fails or waits; a dropped alert is logged and counted.
/// </summary>
public sealed partial class LiveAlertIO(
    TimeProvider timeProvider,
    ILogger<LiveAlertIO> logger,
    GrimoireMetrics? metrics = null) : IAlertIO, IWarningsIO
{
    public const int QueueCapacity = 256;

    private readonly Atom<WarningBatch> _batch = Atom(WarningBatch.Empty);

    private readonly Channel<Alert> _urgent = Channel.CreateBounded<Alert>(new BoundedChannelOptions(QueueCapacity)
    {
        SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait
    });

    /// <summary>The urgent alerts waiting to be posted.</summary>
    internal ChannelReader<Alert> Urgent => this._urgent.Reader;

    /// <summary>How many kinds of warning the batch holds.</summary>
    internal int BatchedKinds => this._batch.Value.Pending.Count;

    public IO<Unit> Send(Alert alert) =>
        IO.lift(() =>
        {
            var kept = alert.Severity switch
            {
                AlertSeverity.Warning => AddWarning(alert),
                AlertSeverity.Urgent => QueueUrgent(alert),
                _ => throw new UnreachableException($"Unhandled alert severity {alert.Severity}.")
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

    [LoggerMessage(LogLevel.Warning, "Dropped warning {AlertType}: the batch holds {MaxKinds} kinds")]
    private static partial void LogWarningDropped(ILogger logger, AlertType alertType, int maxKinds);

    [LoggerMessage(LogLevel.Warning, "Dropped urgent alert {AlertType}: the queue is full")]
    private static partial void LogUrgentDropped(ILogger logger, AlertType alertType);
}
