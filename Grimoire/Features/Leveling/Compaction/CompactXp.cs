// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Data;
using Grimoire.Features.Leveling.Gain;
using Grimoire.Features.Shared.Alerts;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using LanguageExt;
using LanguageExt.Traits;
using Unit = LanguageExt.Unit;

namespace Grimoire.Features.Leveling.Compaction;

/// <summary>Whether a batch's totals survived the fold. Pure.</summary>
public abstract record CompactionCheck
{
    private CompactionCheck()
    {
    }

    public sealed record Matched(int Members) : CompactionCheck;

    /// <param name="Members">How many members' totals differ, or are missing from one read.</param>
    /// <param name="Difference">The sum of after minus before over those members.</param>
    public sealed record Mismatched(int Members, long Difference) : CompactionCheck;

    /// <summary>Matched when every member has the same total in both reads, and no member is in only one.</summary>
    [Pure]
    public static CompactionCheck Of(HashMap<XpMember, long> before, HashMap<XpMember, long> after)
    {
        var differing = toSeq(before.Keys.Concat(after.Keys).Distinct())
            .Filter(member => before.Find(member) != after.Find(member))
            .Map(member => after.Find(member).IfNone(0) - before.Find(member).IfNone(0));

        return differing.IsEmpty
            ? new Matched(before.Count)
            : new Mismatched(differing.Count, differing.Fold(0L, (sum, difference) => sum + difference));
    }
}

/// <summary>A batch whose totals changed in the fold; it was rolled back.</summary>
public sealed class CompactionMismatchException(CompactionCheck.Mismatched check)
    : Exception($"XP compaction changed the totals of {check.Members} member(s) by {check.Difference} in all; "
                + "the batch was rolled back.")
{
    public CompactionCheck.Mismatched Check { get; } = check;
}

/// <summary>
///     Folds each member's earned entries older than the cutoff into one compacted entry, a batch of members at a
///     time, until a batch folds nobody. Each batch is one transaction that commits only when every member's total
///     is the same after the fold as before; a batch that differs is rolled back, raises an urgent alert and stops the
///     run.
/// </summary>
public static class CompactXp<RT>
    where RT : Has<Eff<RT>, IDatabaseIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, IAlertIO>, Has<Eff<RT>, ILogIO>
{
    /// <summary>The most members one batch folds.</summary>
    public const int MemberBatch = 200;

    public static Eff<RT, Unit> Run(DateTimeOffset cutoff) =>
        from folded in Batch(cutoff)
        from _ in Next(folded, cutoff)
        select unit;

    /// <summary>Another batch while the last one folded anyone.</summary>
    private static Eff<RT, Unit> Next(int folded, DateTimeOffset cutoff) =>
        folded == 0 ? Effect.Done<RT>() : Run(cutoff);

    /// <summary>One batch: how many members it folded, 0 when none were left.</summary>
    public static Eff<RT, int> Batch(DateTimeOffset cutoff) =>
        from result in Boundary<RT>.Attempt(Db<RT>.Transaction(session => Fold(session, cutoff),
            IsolationLevel.RepeatableRead))
        from members in Reported(result)
        select members;

    private static IO<(XpSql.Folded Folded, CompactionCheck Check)> Fold(IDatabaseSession session,
        DateTimeOffset cutoff) =>
        from candidates in session.Query<XpSql.Candidate>(XpSql.CompactionCandidates(cutoff, MemberBatch))
        from result in Fold(session, candidates.Map(candidate => candidate.Member), cutoff)
        select result;

    /// <summary>Nothing to fold without candidates.</summary>
    private static IO<(XpSql.Folded Folded, CompactionCheck Check)> Fold(IDatabaseSession session,
        Seq<XpMember> members, DateTimeOffset cutoff) =>
        members.IsEmpty
            ? IO.pure((new XpSql.Folded(0, 0), (CompactionCheck)new CompactionCheck.Matched(0)))
            : Folded(session, members, cutoff);

    private static IO<(XpSql.Folded Folded, CompactionCheck Check)> Folded(IDatabaseSession session,
        Seq<XpMember> members, DateTimeOffset cutoff) =>
        from before in session.Query<XpSql.MemberTotal>(XpSql.Totals(members))
        from folded in session.QuerySingle<XpSql.Folded>(XpSql.Fold(members, cutoff))
        from after in session.Query<XpSql.MemberTotal>(XpSql.Totals(members))
        from checkedFold in Checked(folded, CompactionCheck.Of(ByMember(before), ByMember(after)))
        select checkedFold;

    /// <summary>The fold and its check; a mismatch fails the transaction.</summary>
    private static IO<(XpSql.Folded Folded, CompactionCheck Check)> Checked(XpSql.Folded folded,
        CompactionCheck check) =>
        check is CompactionCheck.Mismatched mismatched
            ? IO.fail<(XpSql.Folded, CompactionCheck)>(Error.New(new CompactionMismatchException(mismatched)))
            : IO.pure((folded, check));

    [Pure]
    private static HashMap<XpMember, long> ByMember(Seq<XpSql.MemberTotal> totals) =>
        toHashMap(totals.Map(total => (total.Member, total.Total)));

    /// <summary>The check on the span; a committed batch counted, a mismatch alerted and failed.</summary>
    private static Eff<RT, int> Reported(Fin<(XpSql.Folded Folded, CompactionCheck Check)> result) =>
        result.Match(
            committed =>
                from _ in Effect.Unless(committed.Folded.Members == 0, LevelingTelemetry<RT>.Checked(true))
                from __ in LevelingTelemetry<RT>.Compacted(committed.Folded.Members, committed.Folded.Rows)
                select committed.Folded.Members,
            error => Boundary<RT>.ExceptionOf(error).Case is CompactionMismatchException mismatch
                ? Mismatch(mismatch, error)
                : Eff<RT, int>.Fail(error));

    private static Eff<RT, int> Mismatch(CompactionMismatchException mismatch, Error error) =>
        from _ in LevelingTelemetry<RT>.Checked(false)
        from __ in Alerts<RT>.Send(new Alert
        {
            Severity = AlertSeverity.Urgent,
            Type = "CompactionMismatch",
            Message = mismatch.Message,
            Exception = mismatch
        })
        from failed in Eff<RT, int>.Fail(error)
        select failed;
}
