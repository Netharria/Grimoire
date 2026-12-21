// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Data;
using Grimoire.Features.Shared.Alerts;
using Grimoire.Features.Shared.Compaction;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.CustomCommands.Compaction;

/// <summary>
///     Folds each member's uses of a command older than the cutoff into one row holding their count, a batch of keys
///     at a time. Each batch is one transaction that commits only when every key's uses are the same after the fold
///     as before; a batch that differs is rolled back, raises an urgent alert and fails.
/// </summary>
public static class CompactUsage<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, IAlertIO>, Has<Eff<RT>, ILogIO>
{
    /// <summary>The most keys one batch folds.</summary>
    public const int KeyBatch = 200;

    /// <summary>One batch: how many keys it folded, 0 when none were left.</summary>
    public static Eff<RT, int> Batch(DateTimeOffset cutoff) =>
        from result in Boundary<RT>.Attempt(Db<RT>.Transaction(session => Fold(session, cutoff),
            IsolationLevel.RepeatableRead))
        from keys in Reported(result)
        select keys;

    private static IO<(CustomCommandSql.Folded Folded, CompactionCheck Check)> Fold(IDatabaseSession session,
        DateTimeOffset cutoff) =>
        from candidates in session.Query<CustomCommandSql.Candidate>(
            CustomCommandSql.CompactionCandidates(cutoff, KeyBatch))
        from result in Fold(session, candidates.Map(candidate => candidate.Key), cutoff)
        select result;

    /// <summary>Nothing to fold without candidates.</summary>
    private static IO<(CustomCommandSql.Folded Folded, CompactionCheck Check)> Fold(IDatabaseSession session,
        Seq<UsageKey> keys, DateTimeOffset cutoff) =>
        keys.IsEmpty
            ? IO.pure((new CustomCommandSql.Folded(0, 0), (CompactionCheck)new CompactionCheck.Matched(0)))
            : Folded(session, keys, cutoff);

    private static IO<(CustomCommandSql.Folded Folded, CompactionCheck Check)> Folded(IDatabaseSession session,
        Seq<UsageKey> keys, DateTimeOffset cutoff) =>
        from before in session.Query<CustomCommandSql.KeyTotal>(CustomCommandSql.UseTotals(keys))
        from folded in session.QuerySingle<CustomCommandSql.Folded>(CustomCommandSql.FoldUses(keys, cutoff))
        from after in session.Query<CustomCommandSql.KeyTotal>(CustomCommandSql.UseTotals(keys))
        from checkedFold in Checked(folded, CompactionCheck.Of(ByKey(before), ByKey(after)))
        select checkedFold;

    /// <summary>The fold and its check; a mismatch fails the transaction.</summary>
    private static IO<(CustomCommandSql.Folded Folded, CompactionCheck Check)> Checked(
        CustomCommandSql.Folded folded, CompactionCheck check) =>
        check is CompactionCheck.Mismatched mismatched
            ? IO.fail<(CustomCommandSql.Folded, CompactionCheck)>(
                Error.New(new CompactionMismatchException("Command usage", "member command", mismatched)))
            : IO.pure((folded, check));

    [Pure]
    private static HashMap<UsageKey, long> ByKey(Seq<CustomCommandSql.KeyTotal> totals) =>
        toHashMap(totals.Map(total => (total.Key, total.Total)));

    /// <summary>The check on the span; a committed batch counted, a mismatch alerted and failed.</summary>
    private static Eff<RT, int> Reported(Fin<(CustomCommandSql.Folded Folded, CompactionCheck Check)> result) =>
        result.Match(
            committed =>
                from _ in Effect.Unless(committed.Folded.Keys == 0, CustomCommandTelemetry<RT>.Checked(true))
                from __ in CustomCommandTelemetry<RT>.Compacted(committed.Folded.Keys, committed.Folded.Rows)
                select committed.Folded.Keys,
            error => Boundary<RT>.ExceptionOf(error).Case is CompactionMismatchException mismatch
                ? Mismatch(mismatch, error)
                : Eff<RT, int>.Fail(error));

    private static Eff<RT, int> Mismatch(CompactionMismatchException mismatch, Error error) =>
        from _ in CustomCommandTelemetry<RT>.Checked(false)
        from __ in Alerts<RT>.Send(new Alert
        {
            Severity = AlertSeverity.Urgent,
            Type = AlertType.CompactionMismatch,
            Message = mismatch.Message,
            Exception = mismatch
        })
        from failed in Eff<RT, int>.Fail(error)
        select failed;
}
