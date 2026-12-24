// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Data;
using Grimoire.Features.Shared.Alerts;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Workers;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Shared.Compaction;

/// <summary>
///     A ledger's compaction worker. Each minute it folds batches of the run under way, in key order, for up to
///     <see cref="TickBudget" />; when none is under way, it starts one if a day has passed since the last finished run
///     (or none has finished since startup), folding entries older than the ledger's
///     <see cref="CompactionLedger{TKey,TCandidate,TTotal}.Kept" />. A batch that reads no key ends the run.
/// </summary>
internal abstract class CompactionWorker<TKey, TCandidate, TTotal>(
    GrimoireEnv env,
    CompactionLedger<TKey, TCandidate, TTotal> ledger
) : EffectBackgroundService(env, TimeSpan.FromMinutes(1))
    where TKey : notnull
{
    /// <summary>How often compaction runs after the first.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromDays(1);

    /// <summary>How long one tick starts new batches for.</summary>
    public static readonly TimeSpan TickBudget = TimeSpan.FromSeconds(10);

    private readonly Atom<CompactionState<TKey>> _state = Atom(CompactionState<TKey>.Initial);

    protected override Eff<GrimoireRuntime, Unit> Tick() =>
        from now in Clock<GrimoireRuntime>.UtcNow
        from _ in Effect.ForSome(this._state.Value.Current(now, Every, ledger.Kept), run =>
            this.Batches(run, now + TickBudget)
        )
        select unit;

    /// <summary>
    ///     Batches until the run ends, a batch fails or is held back (the state isn't replaced), or
    ///     <paramref name="until" /> passes.
    /// </summary>
    private Eff<GrimoireRuntime, Unit> Batches(
        CompactionState<TKey>.Running run,
        DateTimeOffset until
    ) =>
        from _ in this.Batch(run)
        from now in Clock<GrimoireRuntime>.UtcNow
        from __ in this.Next(run, this._state.Value, now, until)
        select unit;

    /// <summary>One batch as the tick's item; the state moves only when the batch succeeds.</summary>
    private Eff<GrimoireRuntime, Unit> Batch(CompactionState<TKey>.Running run) =>
        this.Items.Item(
            ledger.Item,
            from batch in Compact<GrimoireRuntime>.Batch(ledger, run.Cutoff, run.Cursor)
            from _ in this.Moved(CompactionState<TKey>.After(run, batch))
            select unit
        );

    private Eff<GrimoireRuntime, Unit> Next(
        CompactionState<TKey>.Running previous,
        CompactionState<TKey> state,
        DateTimeOffset now,
        DateTimeOffset until
    ) =>
        state is CompactionState<TKey>.Running running
        && !ReferenceEquals(running, previous)
        && now < until
            ? this.Batches(running, until)
            : Effect.Done<GrimoireRuntime>();

    private Eff<GrimoireRuntime, Unit> Moved(CompactionState<TKey> next) =>
        Eff<GrimoireRuntime, Unit>.Lift(() =>
        {
            this._state.Swap(_ => next);
            return unit;
        });
}

/// <summary>
///     Folds each key's entries older than the cutoff into one, a batch of keys at a time. Each batch is one
///     transaction that commits only when every key's total is the same after the fold as before; a batch that
///     differs is rolled back, raises an urgent alert and fails.
/// </summary>
public static class Compact<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, IAlertIO>,
        Has<Eff<RT>, ILogIO>
{
    /// <summary>
    ///     One batch of the keys after <paramref name="after" />: how many it folded, and the last key it read (None
    ///     when none were left).
    /// </summary>
    public static Eff<RT, CompactionBatch<TKey>> Batch<TKey, TCandidate, TTotal>(
        CompactionLedger<TKey, TCandidate, TTotal> ledger,
        DateTimeOffset cutoff,
        Option<TKey> after
    )
        where TKey : notnull =>
        from result in Boundary<RT>.Attempt(
            Db<RT>.Transaction(
                session => Fold(ledger, session, cutoff, after),
                IsolationLevel.RepeatableRead
            )
        )
        from keys in Reported(ledger, result.Map(batch => (batch.Folded, batch.Check)))
        select new CompactionBatch<TKey>(keys, result.Map(batch => batch.Last).IfFail(None));

    private static IO<(CompactionSql.Folded Folded, CompactionCheck Check, Option<TKey> Last)> Fold<
        TKey,
        TCandidate,
        TTotal
    >(
        CompactionLedger<TKey, TCandidate, TTotal> ledger,
        IDatabaseSession session,
        DateTimeOffset cutoff,
        Option<TKey> after
    )
        where TKey : notnull =>
        from candidates in session.Query<TCandidate>(
            ledger.Candidates(cutoff, after, CompactionSql.BatchSize)
        )
        let keys = candidates.Map(ledger.KeyOf)
        from result in Fold(ledger, session, keys, cutoff)
        select (result.Folded, result.Check, keys.Last);

    /// <summary>Nothing to fold without candidates.</summary>
    private static IO<(CompactionSql.Folded Folded, CompactionCheck Check)> Fold<
        TKey,
        TCandidate,
        TTotal
    >(
        CompactionLedger<TKey, TCandidate, TTotal> ledger,
        IDatabaseSession session,
        Seq<TKey> keys,
        DateTimeOffset cutoff
    )
        where TKey : notnull =>
        keys.IsEmpty
            ? IO.pure((new CompactionSql.Folded(0, 0), new CompactionCheck.Matched(0).As()))
            : Folded(ledger, session, keys, cutoff);

    private static IO<(CompactionSql.Folded Folded, CompactionCheck Check)> Folded<
        TKey,
        TCandidate,
        TTotal
    >(
        CompactionLedger<TKey, TCandidate, TTotal> ledger,
        IDatabaseSession session,
        Seq<TKey> keys,
        DateTimeOffset cutoff
    )
        where TKey : notnull =>
        from before in session.Query<TTotal>(ledger.Totals(keys))
        from folded in session.QuerySingle<CompactionSql.Folded>(ledger.Fold(keys, cutoff))
        from after in session.Query<TTotal>(ledger.Totals(keys))
        from checkedFold in Checked(
            ledger,
            folded,
            CompactionCheck.Of(ByKey(ledger, before), ByKey(ledger, after))
        )
        select checkedFold;

    /// <summary>The fold and its check; a mismatch fails the transaction.</summary>
    private static IO<(CompactionSql.Folded Folded, CompactionCheck Check)> Checked<
        TKey,
        TCandidate,
        TTotal
    >(
        CompactionLedger<TKey, TCandidate, TTotal> ledger,
        CompactionSql.Folded folded,
        CompactionCheck check
    )
        where TKey : notnull =>
        check is CompactionCheck.Mismatched mismatched
            ? IO.fail<(CompactionSql.Folded, CompactionCheck)>(
                Error.New(new CompactionMismatchException(ledger.What, ledger.KeyNoun, mismatched))
            )
            : IO.pure((folded, check));

    [Pure]
    private static HashMap<TKey, long> ByKey<TKey, TCandidate, TTotal>(
        CompactionLedger<TKey, TCandidate, TTotal> ledger,
        Seq<TTotal> totals
    )
        where TKey : notnull => toHashMap(totals.Map(ledger.TotalOf));

    /// <summary>The check on the span; a committed batch counted, a mismatch alerted and failed.</summary>
    private static Eff<RT, int> Reported<TKey, TCandidate, TTotal>(
        CompactionLedger<TKey, TCandidate, TTotal> ledger,
        Fin<(CompactionSql.Folded Folded, CompactionCheck Check)> result
    )
        where TKey : notnull =>
        result.Match(
            committed =>
                from _ in Effect.Unless(
                    committed.Folded.Keys == 0,
                    CompactionTelemetry<RT>.Checked(ledger.Names, true)
                )
                from __ in CompactionTelemetry<RT>.Compacted(
                    ledger.Names,
                    committed.Folded.Keys,
                    committed.Folded.Rows
                )
                select committed.Folded.Keys,
            error =>
                Boundary<RT>.ExceptionOf(error).Case is CompactionMismatchException mismatch
                    ? Mismatch(ledger.Names, mismatch, error)
                    : Eff<RT, int>.Fail(error)
        );

    private static Eff<RT, int> Mismatch(
        CompactionNames names,
        CompactionMismatchException mismatch,
        Error error
    ) =>
        from _ in CompactionTelemetry<RT>.Checked(names, false)
        from __ in Alerts<RT>.Send(
            new Alert
            {
                Severity = AlertSeverity.Urgent,
                Type = AlertType.CompactionMismatch,
                Message = mismatch.Message,
                Exception = mismatch,
            }
        )
        from failed in Eff<RT, int>.Fail(error)
        select failed;
}
