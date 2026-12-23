// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Data;
using LanguageExt;

namespace Grimoire.Features.Shared.Compaction;

/// <summary>
///     One ledger that compaction folds: how long its entries stay one row each, its statements, how its rows name a
///     key, and its names in the worker item, the mismatch alert and telemetry.
/// </summary>
/// <param name="Item">The worker item's name: "xp ledger".</param>
/// <param name="What">What the mismatch alert calls the ledger, at the start of a sentence: "XP".</param>
/// <param name="KeyNoun">What the mismatch alert calls one key: "member".</param>
/// <param name="Kept">How long entries stay one row each: the cutoff is this long before a run starts.</param>
/// <param name="Candidates">
///     The keys with entries older than the cutoff, in key order after the given key (or from the first), at most a
///     batch of them.
/// </param>
/// <param name="Totals">Each key's total, read before and after the fold.</param>
/// <param name="Fold">The fold, returning a <see cref="CompactionSql.Folded" />.</param>
public sealed record CompactionLedger<TKey, TCandidate, TTotal>(
    string Item,
    string What,
    string KeyNoun,
    TimeSpan Kept,
    Func<DateTimeOffset, Option<TKey>, int, Sql> Candidates,
    Func<TCandidate, TKey> KeyOf,
    Func<Seq<TKey>, Sql> Totals,
    Func<TTotal, (TKey Key, long Total)> TotalOf,
    Func<Seq<TKey>, DateTimeOffset, Sql> Fold,
    CompactionNames Names
)
    where TKey : notnull;

/// <summary>What every ledger's fold shares.</summary>
public static class CompactionSql
{
    /// <summary>The most keys one batch folds.</summary>
    public const int BatchSize = 200;

    /// <summary>What a ledger's fold returns: how many keys and rows it folded.</summary>
    public sealed record Folded(int Keys, int Rows);
}
