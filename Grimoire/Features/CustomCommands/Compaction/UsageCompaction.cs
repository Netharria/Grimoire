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
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Workers;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.CustomCommands.Compaction;

/// <summary>
///     The command usage compaction worker. Each minute it folds one batch of the run under way; when none is, it
///     starts one if a day has passed since the last finished run (or none has finished since startup), folding uses
///     older than <see cref="Kept" />. A batch that folds nothing ends the run.
/// </summary>
internal sealed class UsageCompaction(GrimoireEnv env)
    : EffectBackgroundService(env, TimeSpan.FromMinutes(1))
{
    /// <summary>How long uses stay one row each: longer than any count that reads them by date.</summary>
    public static readonly TimeSpan Kept = TimeSpan.FromDays(366);

    /// <summary>How often compaction runs after the first.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromDays(1);

    private readonly Atom<CompactionState> _state = Atom(CompactionState.Initial);

    protected override Eff<GrimoireRuntime, Unit> Tick() =>
        from now in Clock<GrimoireRuntime>.UtcNow
        from _ in Effect.ForSome(this._state.Value.Current(now, Every, Kept), Batch)
        select unit;

    /// <summary>One batch as the tick's item; the state moves only when the batch succeeds.</summary>
    private Eff<GrimoireRuntime, Unit> Batch(CompactionState.Running run) =>
        Items.Item(
            "command usage",
            from folded in CompactUsage<GrimoireRuntime>.Batch(run.Cutoff)
            from _ in Moved(CompactionState.After(run, folded))
            select unit
        );

    private Eff<GrimoireRuntime, Unit> Moved(CompactionState next) =>
        Eff<GrimoireRuntime, Unit>.Lift(() =>
        {
            this._state.Swap(_ => next);
            return unit;
        });
}

/// <summary>
///     Folds each member's uses of a command older than the cutoff into one row holding their count, a batch of keys
///     at a time. Each batch is one transaction that commits only when every key's uses are the same after the fold
///     as before; a batch that differs is rolled back, raises an urgent alert and fails.
/// </summary>
public static class CompactUsage<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, IAlertIO>,
        Has<Eff<RT>, ILogIO>
{
    /// <summary>One batch: how many keys it folded, 0 when none were left.</summary>
    public static Eff<RT, int> Batch(DateTimeOffset cutoff) =>
        from result in Boundary<RT>.Attempt(
            Db<RT>.Transaction(session => Fold(session, cutoff), IsolationLevel.RepeatableRead)
        )
        from keys in Reported(result)
        select keys;

    private static IO<(CustomCommandSql.Folded Folded, CompactionCheck Check)> Fold(
        IDatabaseSession session,
        DateTimeOffset cutoff
    ) =>
        from candidates in session.Query<CustomCommandSql.Candidate>(
            CustomCommandSql.CompactionCandidates(cutoff, KeyBatch)
        )
        from result in Fold(session, candidates.Map(candidate => candidate.Key), cutoff)
        select result;

    private static IO<(CustomCommandSql.Folded Folded, CompactionCheck Check)> Folded(
        IDatabaseSession session,
        Seq<UsageKey> keys,
        DateTimeOffset cutoff
    ) =>
        from before in session.Query<CustomCommandSql.KeyTotal>(CustomCommandSql.UseTotals(keys))
        from folded in session.QuerySingle<CustomCommandSql.Folded>(
            CustomCommandSql.FoldUses(keys, cutoff)
        )
        from after in session.Query<CustomCommandSql.KeyTotal>(CustomCommandSql.UseTotals(keys))
        from checkedFold in Checked(folded, CompactionCheck.Of(ByKey(before), ByKey(after)))
        select checkedFold;

    /// <summary>The fold and its check; a mismatch fails the transaction.</summary>
    private static IO<(CustomCommandSql.Folded Folded, CompactionCheck Check)> Checked(
        CustomCommandSql.Folded folded,
        CompactionCheck check
    ) =>
        check is CompactionCheck.Mismatched mismatched
            ? IO.fail<(CustomCommandSql.Folded, CompactionCheck)>(
                Error.New(
                    new CompactionMismatchException("Command usage", "member command", mismatched)
                )
            )
            : IO.pure((folded, check));

    [Pure]
    private static HashMap<UsageKey, long> ByKey(Seq<CustomCommandSql.KeyTotal> totals) =>
        toHashMap(totals.Map(total => (total.Key, total.Total)));

    /// <summary>The most keys one batch folds.</summary>
    public const int KeyBatch = 200;

    /// <summary>Nothing to fold without candidates.</summary>
    private static IO<(CustomCommandSql.Folded Folded, CompactionCheck Check)> Fold(
        IDatabaseSession session,
        Seq<UsageKey> keys,
        DateTimeOffset cutoff
    ) =>
        keys.IsEmpty
            ? IO.pure(
                (new CustomCommandSql.Folded(0, 0), (CompactionCheck)new CompactionCheck.Matched(0))
            )
            : Folded(session, keys, cutoff);

    /// <summary>The check on the span; a committed batch counted, a mismatch alerted and failed.</summary>
    private static Eff<RT, int> Reported(
        Fin<(CustomCommandSql.Folded Folded, CompactionCheck Check)> result
    ) =>
        result.Match(
            committed =>
                from _ in Effect.Unless(
                    committed.Folded.Keys == 0,
                    CustomCommandTelemetry<RT>.Checked(true)
                )
                from __ in CustomCommandTelemetry<RT>.Compacted(
                    committed.Folded.Keys,
                    committed.Folded.Rows
                )
                select committed.Folded.Keys,
            error =>
                Boundary<RT>.ExceptionOf(error).Case is CompactionMismatchException mismatch
                    ? Mismatch(mismatch, error)
                    : Eff<RT, int>.Fail(error)
        );

    private static Eff<RT, int> Mismatch(CompactionMismatchException mismatch, Error error) =>
        from _ in CustomCommandTelemetry<RT>.Checked(false)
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
