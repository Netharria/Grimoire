// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Shared.Alerts;

/// <summary>The warnings raised since the last flush, at most 200 kinds. Immutable.</summary>
public sealed record WarningBatch(HashMap<AlertKey, PendingWarning> Pending)
{
    public const int MaxKinds = 200;

    public static WarningBatch Empty { get; } = new(HashMap<AlertKey, PendingWarning>());

    public bool IsEmpty => this.Pending.IsEmpty;

    /// <summary>
    ///     The batch with the warning merged in, and whether it was kept: a known key always merges; a new key is
    ///     dropped once the batch holds 200 kinds.
    /// </summary>
    [Pure]
    public (WarningBatch Batch, bool Kept) Add(Alert alert, DateTimeOffset now)
    {
        var incoming = PendingWarning.From(alert, now);
        return this
            .Pending.Find(incoming.Key)
            .Match(
                existing =>
                    (
                        new WarningBatch(
                            this.Pending.SetItem(incoming.Key, existing.Merge(incoming))
                        ),
                        true
                    ),
                () =>
                    this.Pending.Count >= MaxKinds
                        ? (this, false)
                        : (new WarningBatch(this.Pending.Add(incoming.Key, incoming)), true)
            );
    }

    /// <summary>
    ///     The batch with warnings that failed to flush merged back in, ahead of what arrived since. It may hold more
    ///     than 200 kinds until the next drain.
    /// </summary>
    [Pure]
    public WarningBatch Restore(Seq<PendingWarning> failed) =>
        new(
            failed.Fold(this.Pending, (pending, warning) =>
                pending.AddOrUpdate(warning.Key, arrived => warning.Merge(arrived), warning)
            )
        );
}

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
    Seq<GuildId> Guilds
)
{
    [Pure]
    public static PendingWarning From(Alert alert, DateTimeOffset now) =>
        new(
            alert.Key,
            alert.Type,
            alert.Discriminator.Map(discriminator =>
                discriminator.Length > MaxDiscriminatorLength
                    ? discriminator[..MaxDiscriminatorLength]
                    : discriminator
            ),
            alert.Exception.Map(ExceptionTypeName.Of),
            alert.Message.Length > MaxSampleLength
                ? alert.Message[..MaxSampleLength]
                : alert.Message,
            OccurrenceCount.One,
            now,
            now,
            alert.Guild.ToSeq()
        );

    public const int MaxGuilds = 20;
    public const int MaxSampleLength = 1000;
    public const int MaxDiscriminatorLength = 100;

    /// <summary>Counts add, the earlier first time and later last time win, this sample is kept, guilds join.</summary>
    [Pure]
    public PendingWarning Merge(PendingWarning other) =>
        this with
        {
            Count = this.Count + other.Count,
            FirstSeen = this.FirstSeen < other.FirstSeen ? this.FirstSeen : other.FirstSeen,
            LastSeen = this.LastSeen > other.LastSeen ? this.LastSeen : other.LastSeen,
            Guilds = MergeGuilds(this.Guilds, other.Guilds),
        };

    /// <summary>The first list's guilds, then the second's new ones, up to 20.</summary>
    [Pure]
    public static Seq<GuildId> MergeGuilds(Seq<GuildId> first, Seq<GuildId> second) =>
        (first + second).Distinct().Take(MaxGuilds).ToSeq();
}

/// <summary>The batched warnings, as effects.</summary>
public static class Warnings<RT>
    where RT : Has<Eff<RT>, IWarningsIO>
{
    public static Eff<RT, Seq<PendingWarning>> Drain => Trait.Bind(warnings => warnings.Drain);

    private static Eff<RT, IWarningsIO> Trait => Has<Eff<RT>, RT, IWarningsIO>.ask.As();

    public static Eff<RT, Unit> Restore(Seq<PendingWarning> failed) =>
        Trait.Bind(warnings => warnings.Restore(failed));
}

/// <summary>The batched warnings, for the worker that writes them.</summary>
public interface IWarningsIO
{
    /// <summary>Every batched warning; the batch is empty after.</summary>
    IO<Seq<PendingWarning>> Drain { get; }

    /// <summary>Puts back warnings that failed to flush.</summary>
    IO<Unit> Restore(Seq<PendingWarning> failed);
}
