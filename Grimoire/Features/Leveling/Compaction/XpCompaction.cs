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

namespace Grimoire.Features.Leveling.Compaction;

/// <summary>
///     The XP compaction worker. Each minute it folds one batch of the run under way; when none is, it starts one if a
///     day has passed since the last finished run (or none has finished since startup), folding earned entries older
///     than <see cref="Kept" />. A batch that folds nobody ends the run.
/// </summary>
internal sealed class XpCompaction(GrimoireEnv env)
    : EffectBackgroundService(env, TimeSpan.FromMinutes(1))
{
    /// <summary>How long earned entries stay one row each.</summary>
    public static readonly TimeSpan Kept = TimeSpan.FromDays(30);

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
            "xp ledger",
            from folded in CompactXp<GrimoireRuntime>.Batch(run.Cutoff)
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
///     Folds each member's earned entries older than the cutoff into one compacted entry, a batch of members at a
///     time. Each batch is one transaction that commits only when every member's total is the same after the fold as
///     before; a batch that differs is rolled back, raises an urgent alert and fails.
/// </summary>
public static class CompactXp<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, IAlertIO>,
        Has<Eff<RT>, ILogIO>
{
    /// <summary>One batch: how many members it folded, 0 when none were left.</summary>
    public static Eff<RT, int> Batch(DateTimeOffset cutoff) =>
        from result in Boundary<RT>.Attempt(
            Db<RT>.Transaction(session => Fold(session, cutoff), IsolationLevel.RepeatableRead)
        )
        from members in Reported(result)
        select members;

    private static IO<(XpSql.Folded Folded, CompactionCheck Check)> Fold(
        IDatabaseSession session,
        DateTimeOffset cutoff
    ) =>
        from candidates in session.Query<XpSql.Candidate>(
            XpSql.CompactionCandidates(cutoff, MemberBatch)
        )
        from result in Fold(session, candidates.Map(candidate => candidate.Member), cutoff)
        select result;

    private static IO<(XpSql.Folded Folded, CompactionCheck Check)> Folded(
        IDatabaseSession session,
        Seq<XpMember> members,
        DateTimeOffset cutoff
    ) =>
        from before in session.Query<XpSql.MemberTotal>(XpSql.Totals(members))
        from folded in session.QuerySingle<XpSql.Folded>(XpSql.Fold(members, cutoff))
        from after in session.Query<XpSql.MemberTotal>(XpSql.Totals(members))
        from checkedFold in Checked(folded, CompactionCheck.Of(ByMember(before), ByMember(after)))
        select checkedFold;

    /// <summary>The fold and its check; a mismatch fails the transaction.</summary>
    private static IO<(XpSql.Folded Folded, CompactionCheck Check)> Checked(
        XpSql.Folded folded,
        CompactionCheck check
    ) =>
        check is CompactionCheck.Mismatched mismatched
            ? IO.fail<(XpSql.Folded, CompactionCheck)>(
                Error.New(new CompactionMismatchException("XP", "member", mismatched))
            )
            : IO.pure((folded, check));

    [Pure]
    private static HashMap<XpMember, long> ByMember(Seq<XpSql.MemberTotal> totals) =>
        toHashMap(totals.Map(total => (total.Member, total.Total)));

    /// <summary>The most members one batch folds.</summary>
    public const int MemberBatch = 200;

    /// <summary>Nothing to fold without candidates.</summary>
    private static IO<(XpSql.Folded Folded, CompactionCheck Check)> Fold(
        IDatabaseSession session,
        Seq<XpMember> members,
        DateTimeOffset cutoff
    ) =>
        members.IsEmpty
            ? IO.pure((new XpSql.Folded(0, 0), (CompactionCheck)new CompactionCheck.Matched(0)))
            : Folded(session, members, cutoff);

    /// <summary>The check on the span; a committed batch counted, a mismatch alerted and failed.</summary>
    private static Eff<RT, int> Reported(
        Fin<(XpSql.Folded Folded, CompactionCheck Check)> result
    ) =>
        result.Match(
            committed =>
                from _ in Effect.Unless(
                    committed.Folded.Members == 0,
                    LevelingTelemetry<RT>.Checked(true)
                )
                from __ in LevelingTelemetry<RT>.Compacted(
                    committed.Folded.Members,
                    committed.Folded.Rows
                )
                select committed.Folded.Members,
            error =>
                Boundary<RT>.ExceptionOf(error).Case is CompactionMismatchException mismatch
                    ? Mismatch(mismatch, error)
                    : Eff<RT, int>.Fail(error)
        );

    private static Eff<RT, int> Mismatch(CompactionMismatchException mismatch, Error error) =>
        from _ in LevelingTelemetry<RT>.Checked(false)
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
