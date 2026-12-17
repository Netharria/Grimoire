// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Leveling;
using Grimoire.Features.Leveling.Compaction;
using Grimoire.Features.Leveling.Gain;
using Grimoire.Features.Shared.Alerts;
using Grimoire.Functional.Data;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.UnitTests.Features.Moderation;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;

namespace Grimoire.UnitTests.Features.Leveling.Compaction;

/// <summary>Whether a batch's totals survived the fold.</summary>
public sealed class CompactionCheckTests
{
    private static readonly XpMember _a = new(new GuildId(1), new UserId(10));
    private static readonly XpMember _b = new(new GuildId(1), new UserId(11));
    private static readonly XpMember _c = new(new GuildId(2), new UserId(10));

    private static HashMap<XpMember, long> Totals(params (XpMember Member, long Total)[] totals) => toHashMap(totals);

    [Fact]
    public void EqualTotals_Match()
        => CompactionCheck.Of(Totals((_a, 100), (_b, -5)), Totals((_b, -5), (_a, 100)))
            .ShouldBe(new CompactionCheck.Matched(2));

    [Fact]
    public void NoMembers_Match() => CompactionCheck.Of(Totals(), Totals()).ShouldBe(new CompactionCheck.Matched(0));

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    [InlineData(1_000_000)]
    public void OneMemberOff_ByAnyAmount_Mismatches(long by)
        => CompactionCheck.Of(Totals((_a, 100), (_b, 50)), Totals((_a, 100 + by), (_b, 50)))
            .ShouldBe(new CompactionCheck.Mismatched(1, by));

    [Fact]
    public void AMemberMissingAfter_Mismatches_ByTheirWholeTotal()
        => CompactionCheck.Of(Totals((_a, 100), (_b, 50)), Totals((_a, 100)))
            .ShouldBe(new CompactionCheck.Mismatched(1, -50));

    [Fact]
    public void AMemberMissingBefore_Mismatches()
        => CompactionCheck.Of(Totals((_a, 100)), Totals((_a, 100), (_c, 7)))
            .ShouldBe(new CompactionCheck.Mismatched(1, 7));

    /// <summary>A member whose total is 0 on one side and absent on the other still differs.</summary>
    [Fact]
    public void AZeroTotalOnOneSideOnly_Mismatches()
        => CompactionCheck.Of(Totals((_a, 0)), Totals()).ShouldBe(new CompactionCheck.Mismatched(1, 0));

    [Fact]
    public void SeveralMembersOff_AreCounted_AndTheirDifferencesSummed()
        => CompactionCheck.Of(Totals((_a, 100), (_b, 50), (_c, 1)), Totals((_a, 90), (_b, 55), (_c, 1)))
            .ShouldBe(new CompactionCheck.Mismatched(2, -5));
}

/// <summary>The compaction run and worker against the fake runtime.</summary>
public sealed class CompactXpTests
{
    private static readonly XpSql.Candidate _first = new(new GuildId(1), new UserId(10));
    private static readonly XpSql.Candidate _second = new(new GuildId(1), new UserId(11));

    private readonly TestEnv _env = new();
    private int _batches;
    private int _totalsRead;

    /// <summary><paramref name="batches" /> batches of two candidates, then none; every total is 100 unless changed.</summary>
    private void Ledger(int batches, Func<int, long>? totalAfterRead = null)
    {
        this._env.Database
            .Returns(XpSql.CompactionCandidatesName, _ => this._batches++ < batches
                ? Seq(_first, _second)
                : Seq<XpSql.Candidate>())
            .Returns(XpSql.TotalsName, _ =>
            {
                var read = ++this._totalsRead;
                var total = totalAfterRead?.Invoke(read) ?? 100;
                return Seq(new XpSql.MemberTotal(_first.Guild, _first.User, total),
                    new XpSql.MemberTotal(_second.Guild, _second.User, 100));
            })
            .Returns(XpSql.FoldName, new XpSql.Folded(2, 9));
    }

    private Task<Fin<LanguageExt.Unit>> Run() =>
        this._env.Run(CompactXp<GrimoireRuntime>.Run(TestEnv.Start - XpCompaction.Kept));

    private Seq<string> Statements =>
        this._env.Journal.Entries.Filter(entry =>
            entry.StartsWith("db ", StringComparison.Ordinal) || entry is "begin" or "commit" or "rollback");

    [Fact]
    public async Task Batches_RepeatUntilOneFoldsNobody()
    {
        Ledger(2);

        await Run().ShouldSucceed();

        this._batches.ShouldBe(3);
        this._env.Journal.Entries.Count(entry => entry == "commit").ShouldBe(3);
        this._env.Telemetry.Added.Filter(added => added.Counter == Counter.XpCompacted)
            .Map(added => (added.Amount, (string)added.Tags.Find(TelemetryNames.XpCompactedKind).IfNone("")))
            .ShouldBe([(9L, "rows"), (2L, "members"), (9L, "rows"), (2L, "members")]);
    }

    [Fact]
    public async Task EachBatch_ReadsTotals_FoldsThenReadsTotalsAgain_InOneTransaction()
    {
        Ledger(1);

        await Run().ShouldSucceed();

        Statements.Take(6).ShouldBe([
            "begin", "db " + XpSql.CompactionCandidatesName, "db " + XpSql.TotalsName, "db " + XpSql.FoldName,
            "db " + XpSql.TotalsName, "commit"
        ]);
    }

    private Task<Fin<LanguageExt.Unit>> RunInASpan() =>
        this._env.Run(Telemetry<GrimoireRuntime>.Span(Operation.Event("probe", None),
            CompactXp<GrimoireRuntime>.Run(TestEnv.Start - XpCompaction.Kept)));

    private Option<object> CheckTag => this._env.Telemetry.Spans.Last().Tagged.Find(TelemetryNames.XpCompactionCheck);

    [Fact]
    public async Task ACommittedBatch_TagsTheCheckMatched()
    {
        Ledger(1);

        await RunInASpan().ShouldSucceed();

        CheckTag.ShouldBe(Some((object)"matched"));
    }

    [Fact]
    public async Task NothingToFold_TagsNoCheck()
    {
        Ledger(0);

        await RunInASpan().ShouldSucceed();

        CheckTag.IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task AMismatch_TagsTheCheckMismatched()
    {
        Ledger(1, read => read == 2 ? 99 : 100);

        (await RunInASpan()).ShouldFail();

        CheckTag.ShouldBe(Some((object)"mismatched"));
    }

    [Fact]
    public async Task TheWorker_FoldsWhatIsThirtyDaysOld()
    {
        Ledger(0);

        await new XpCompaction(this._env.Env).RunTickAsync(CancellationToken.None);

        ModerationFixture.Value(this._env.Database.Calls.Single().Parameters!, "Cutoff")
            .ShouldBe(TestEnv.Start.AddDays(-30));
    }

    [Fact]
    public async Task TheCutoff_IsThirtyDaysBeforeTheClock()
    {
        Ledger(0);

        await Run().ShouldSucceed();

        ModerationFixture.Value(this._env.Database.Calls.Single().Parameters!, "Cutoff")
            .ShouldBe(TestEnv.Start.AddDays(-30));
    }

    [Fact]
    public async Task AMismatch_RollsBack_StopsTheRun_AlertsUrgently_AndCountsNothing()
    {
        Ledger(3, read => read == 2 ? 99 : 100);

        var error = (await Run()).ShouldFail();

        error.Exception.IsSome.ShouldBeTrue();
        this._env.Journal.Entries.ShouldContain("rollback");
        this._env.Journal.Entries.ShouldNotContain("commit");
        this._batches.ShouldBe(1);
        this._env.Telemetry.Added.ShouldNotContain(added => added.Counter == Counter.XpCompacted);
        var alert = this._env.Alerts.Sent.Single();
        alert.Severity.ShouldBe(AlertSeverity.Urgent);
        alert.Type.ShouldBe("CompactionMismatch");
        alert.Message.ShouldBe(
            "XP compaction changed the totals of 1 member(s) by -1 in all; the batch was rolled back.");
    }

    [Fact]
    public async Task AFailedStatement_RollsBack_WithoutTheMismatchAlert()
    {
        Ledger(1);
        this._env.Database.Fails(XpSql.FoldName, new Unavailable("down"));

        (await Run()).ShouldFail().ShouldBeOfType<Unavailable>();

        this._env.Journal.Entries.ShouldContain("rollback");
        this._env.Alerts.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task TheWorker_RunsOnItsFirstTick_ThenOnceADay()
    {
        Ledger(0);
        var worker = new XpCompaction(this._env.Env);

        await worker.RunTickAsync(CancellationToken.None);
        this._env.Clock.Advance(TimeSpan.FromHours(23));
        await worker.RunTickAsync(CancellationToken.None);
        this._env.Clock.Advance(TimeSpan.FromHours(1));
        await worker.RunTickAsync(CancellationToken.None);

        this._batches.ShouldBe(2);
    }

    [Fact]
    public async Task AFailedRun_IsTriedAgain_OnTheNextTick()
    {
        Ledger(0);
        this._env.Database.Fails(XpSql.CompactionCandidatesName, new Unavailable("down"), 1);
        var worker = new XpCompaction(this._env.Env);

        await worker.RunTickAsync(CancellationToken.None);
        this._env.Clock.Advance(TimeSpan.FromHours(1));
        await worker.RunTickAsync(CancellationToken.None);

        this._batches.ShouldBe(1);
        this._env.Journal.Entries.Count(entry => entry == "commit").ShouldBe(1);
    }
}
