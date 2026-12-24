// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.CustomCommands;
using Grimoire.Features.CustomCommands.Compaction;
using Grimoire.Features.Leveling;
using Grimoire.Features.Leveling.Compaction;
using Grimoire.Features.Shared.Compaction;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Data;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.UnitTests.Features.Moderation;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;

namespace Grimoire.UnitTests.Features.Shared.Compaction;

/// <summary>Whether a batch's totals survived the fold.</summary>
public sealed class CompactionCheckTests
{
    private static readonly XpMember _a = new(new GuildId(1), new UserId(10));
    private static readonly XpMember _b = new(new GuildId(1), new UserId(11));
    private static readonly XpMember _c = new(new GuildId(2), new UserId(10));

    private static HashMap<XpMember, long> Totals(params (XpMember Member, long Total)[] totals) =>
        toHashMap(totals);

    [Fact]
    public void EqualTotals_Match() =>
        CompactionCheck
            .Of(Totals((_a, 100), (_b, -5)), Totals((_b, -5), (_a, 100)))
            .ShouldBe(new CompactionCheck.Matched(2));

    [Fact]
    public void NoMembers_Match() =>
        CompactionCheck.Of(Totals(), Totals()).ShouldBe(new CompactionCheck.Matched(0));

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    [InlineData(1_000_000)]
    public void OneMemberOff_ByAnyAmount_Mismatches(long by) =>
        CompactionCheck
            .Of(Totals((_a, 100), (_b, 50)), Totals((_a, 100 + by), (_b, 50)))
            .ShouldBe(new CompactionCheck.Mismatched(1, by));

    [Fact]
    public void AMemberMissingAfter_Mismatches_ByTheirWholeTotal() =>
        CompactionCheck
            .Of(Totals((_a, 100), (_b, 50)), Totals((_a, 100)))
            .ShouldBe(new CompactionCheck.Mismatched(1, -50));

    [Fact]
    public void AMemberMissingBefore_Mismatches() =>
        CompactionCheck
            .Of(Totals((_a, 100)), Totals((_a, 100), (_c, 7)))
            .ShouldBe(new CompactionCheck.Mismatched(1, 7));

    /// <summary>A member whose total is 0 on one side and absent on the other still differs.</summary>
    [Fact]
    public void AZeroTotalOnOneSideOnly_Mismatches() =>
        CompactionCheck
            .Of(Totals((_a, 0)), Totals())
            .ShouldBe(new CompactionCheck.Mismatched(1, 0));

    [Fact]
    public void SeveralMembersOff_AreCounted_AndTheirDifferencesSummed() =>
        CompactionCheck
            .Of(Totals((_a, 100), (_b, 50), (_c, 1)), Totals((_a, 90), (_b, 55), (_c, 1)))
            .ShouldBe(new CompactionCheck.Mismatched(2, -5));
}

/// <summary>The compaction run and worker against the fake runtime, with the XP ledger.</summary>
public sealed class CompactTests
{
    private static readonly XpSql.Candidate _first = new(new GuildId(1), new UserId(10));
    private static readonly XpSql.Candidate _second = new(new GuildId(1), new UserId(11));

    private readonly TestEnv _env = new();
    private int _batches;
    private int _totalsRead;

    private int Commits => this._env.Journal.Entries.Count(entry => entry == "commit");

    private Seq<string> Statements =>
        this._env.Journal.Entries.Filter(entry =>
            entry.StartsWith("db ", StringComparison.Ordinal)
            || entry is "begin" or "commit" or "rollback"
        );

    private Option<object> CheckTag =>
        this._env.Telemetry.Spans.Last().Tagged.Find(LevelingTelemetry.XpCompactionCheck);

    /// <summary>
    ///     <paramref name="batches" /> batches of two candidates, then none; every total is 100 unless changed. Each
    ///     candidates read moves the clock on by <paramref name="readTakes" />.
    /// </summary>
    private void Ledger(
        int batches,
        Func<int, long>? totalAfterRead = null,
        TimeSpan readTakes = default
    )
    {
        this._env.Database.Returns(XpSql.CompactionCandidatesName, _ =>
            {
                this._env.Clock.Advance(readTakes);
                return this._batches++ < batches ? Seq(_first, _second) : Seq<XpSql.Candidate>();
            })
            .Returns(XpSql.TotalsName, _ =>
            {
                var read = ++this._totalsRead;
                var total = totalAfterRead?.Invoke(read) ?? 100;
                return Seq(
                    new XpSql.MemberTotal(_first.Guild, _first.User, total),
                    new XpSql.MemberTotal(_second.Guild, _second.User, 100)
                );
            })
            .Returns(XpSql.FoldName, new CompactionSql.Folded(2, 9));
    }

    private Task<Fin<int>> Batch() =>
        this._env.Run(
            Compact<GrimoireRuntime>
                .Batch(XpLedger.Value, TestEnv.Start - XpLedger.Value.Kept, None)
                .Map(batch => batch.Folded)
        );

    [Fact]
    public async Task ABatch_SaysHowManyMembersItFolded()
    {
        this.Ledger(1);

        (await this.Batch().ShouldSucceed()).ShouldBe(2);
        (await this.Batch().ShouldSucceed()).ShouldBe(0);
    }

    /// <summary>One batch a tick; the run goes on, past its day, until a batch folds nobody, then waits a day.</summary>
    [Fact]
    public async Task TheWorker_FoldsOneBatchATick_UntilOneFoldsNobody()
    {
        this.Ledger(2);
        var worker = new XpCompaction(this._env.Env);

        foreach (var _ in Enumerable.Range(0, 4))
        {
            await worker.RunTickAsync(CancellationToken.None);
            this._env.Clock.Advance(TimeSpan.FromMinutes(1));
        }

        this._batches.ShouldBe(3);
        this.Commits.ShouldBe(3);
        this._env.Telemetry.Added.Filter(added => added.Counter == Counter.XpCompacted)
            .Map(added =>
                (
                    added.Amount,
                    (string)added.Tags.Find(LevelingTelemetry.XpCompactedKind).IfNone("")
                )
            )
            .ShouldBe([(9L, "rows"), (2L, "members"), (9L, "rows"), (2L, "members")]);
    }

    [Fact]
    public async Task EachBatch_ReadsTotals_FoldsThenReadsTotalsAgain_InOneTransaction()
    {
        this.Ledger(1);

        await this.Batch().ShouldSucceed();

        this.Statements.Take(6)
            .ShouldBe([
                "begin",
                "db " + XpSql.CompactionCandidatesName,
                "db " + XpSql.TotalsName,
                "db " + XpSql.FoldName,
                "db " + XpSql.TotalsName,
                "commit",
            ]);
    }

    private Task<Fin<int>> RunInASpan() =>
        this._env.Run(
            Telemetry<GrimoireRuntime>.Span(
                Operation.Event("probe", None),
                Compact<GrimoireRuntime>
                    .Batch(XpLedger.Value, TestEnv.Start - XpLedger.Value.Kept, None)
                    .Map(batch => batch.Folded)
            )
        );

    [Fact]
    public async Task ACommittedBatch_TagsTheCheckMatched()
    {
        this.Ledger(1);

        await this.RunInASpan().ShouldSucceed();

        this.CheckTag.ShouldBe(Some((object)"matched"));
    }

    [Fact]
    public async Task NothingToFold_TagsNoCheck()
    {
        this.Ledger(0);

        await this.RunInASpan().ShouldSucceed();

        this.CheckTag.IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task AMismatch_TagsTheCheckMismatched()
    {
        this.Ledger(1, read => read == 2 ? 99 : 100);

        (await this.RunInASpan()).ShouldFail();

        this.CheckTag.ShouldBe(Some((object)"mismatched"));
    }

    [Fact]
    public async Task TheWorker_FoldsWhatIsThirtyDaysOld()
    {
        this.Ledger(0);

        await new XpCompaction(this._env.Env).RunTickAsync(CancellationToken.None);

        ModerationFixture
            .Value(this._env.Database.Calls.Single().Parameters!, "Cutoff")
            .ShouldBe(TestEnv.Start.AddDays(-30));
    }

    [Fact]
    public async Task TheCutoff_IsThirtyDaysBeforeTheClock()
    {
        this.Ledger(0);

        await this.Batch().ShouldSucceed();

        ModerationFixture
            .Value(this._env.Database.Calls.Single().Parameters!, "Cutoff")
            .ShouldBe(TestEnv.Start.AddDays(-30));
    }

    [Fact]
    public async Task AMismatch_RollsBack_FailsTheBatch_AlertsUrgently_AndCountsNothing()
    {
        this.Ledger(3, read => read == 2 ? 99 : 100);

        var error = (await this.Batch()).ShouldFail();

        error.Exception.IsSome.ShouldBeTrue();
        this._env.Journal.Entries.ShouldContain("rollback");
        this._env.Journal.Entries.ShouldNotContain("commit");
        this._batches.ShouldBe(1);
        this._env.Telemetry.Added.ShouldNotContain(added => added.Counter == Counter.XpCompacted);
        var alert = this._env.Alerts.Sent.Single();
        alert.Severity.ShouldBe(AlertSeverity.Urgent);
        alert.Type.ShouldBe(AlertType.CompactionMismatch);
        alert.Message.ShouldBe(
            "XP compaction changed the totals of 1 member(s) by -1 in all; the batch was rolled back."
        );
    }

    [Fact]
    public async Task AFailedStatement_RollsBack_WithoutTheMismatchAlert()
    {
        this.Ledger(1);
        this._env.Database.Fails(XpSql.FoldName, new Unavailable("down"));

        (await this.Batch()).ShouldFail().ShouldBeOfType<Unavailable>();

        this._env.Journal.Entries.ShouldContain("rollback");
        this._env.Alerts.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task TheWorker_RunsOnItsFirstTick_ThenOnceADay()
    {
        this.Ledger(0);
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
        this.Ledger(0);
        this._env.Database.Fails(XpSql.CompactionCandidatesName, new Unavailable("down"), 1);
        var worker = new XpCompaction(this._env.Env);

        await worker.RunTickAsync(CancellationToken.None);
        this._env.Clock.Advance(TimeSpan.FromHours(1));
        await worker.RunTickAsync(CancellationToken.None);

        this._batches.ShouldBe(1);
        this.Commits.ShouldBe(1);
    }

    /// <summary>A run keeps the cutoff it started with, however long its batches take.</summary>
    [Fact]
    public async Task ARun_KeepsItsCutoff_AcrossTicks()
    {
        this.Ledger(2, readTakes: TimeSpan.FromSeconds(11));
        var worker = new XpCompaction(this._env.Env);

        await worker.RunTickAsync(CancellationToken.None);
        this._env.Clock.Advance(TimeSpan.FromHours(2));
        await worker.RunTickAsync(CancellationToken.None);

        this.CandidateReads(call => ModerationFixture.Value(call.Parameters!, "Cutoff"))
            .ShouldBe([TestEnv.Start.AddDays(-30), TestEnv.Start.AddDays(-30)]);
    }

    [Fact]
    public async Task ATick_FoldsBatches_UntilNoneAreLeft()
    {
        this.Ledger(2);

        await new XpCompaction(this._env.Env).RunTickAsync(CancellationToken.None);

        this._batches.ShouldBe(3);
        this.Commits.ShouldBe(3);
    }

    [Fact]
    public async Task ATick_StopsStartingBatches_AfterItsBudget()
    {
        this.Ledger(5, readTakes: TimeSpan.FromSeconds(4));

        await new XpCompaction(this._env.Env).RunTickAsync(CancellationToken.None);

        this._batches.ShouldBe(3);
    }

    [Fact]
    public async Task EachBatch_StartsAfterThePreviousBatchsLastKey()
    {
        this.Ledger(2);

        await new XpCompaction(this._env.Env).RunTickAsync(CancellationToken.None);

        this.CandidateReads(call => ModerationFixture.Value(call.Parameters!, "AfterUser"))
            .ShouldBe([-1L, (long)_second.User.Value, (long)_second.User.Value]);
    }

    private Seq<object?> CandidateReads(Func<Sql, object?> value) =>
        this
            ._env.Database.Calls.Filter(call => call.Name == XpSql.CompactionCandidatesName)
            .Map(value);

    [Fact]
    public void The_xp_ledger_names_its_items_and_members()
    {
        var ledger = XpLedger.Value;

        (ledger.Item, ledger.What, ledger.KeyNoun, ledger.Kept).ShouldBe(
            ("xp ledger", "XP", "member", TimeSpan.FromDays(30))
        );
        ledger.Names.KeyLabel.ShouldBe("members");
    }
}

/// <summary>The command usage ledger's own names and cutoff, through the shared compaction.</summary>
public sealed class CompactUsageTests
{
    private static readonly CustomCommandSql.Candidate _first = new(
        new GuildId(1),
        CustomCommandName.Create("wave").ShouldSucceed(),
        new UserId(10)
    );

    private readonly TestEnv _env = new();
    private int _totalsRead;

    private void Ledger(Func<int, long>? totalAfterRead = null) =>
        this
            ._env.Database.Returns(CustomCommandSql.CompactionCandidatesName, _first)
            .Returns(CustomCommandSql.UseTotalsName, _ =>
            {
                var read = ++this._totalsRead;
                return Seq(
                    new CustomCommandSql.KeyTotal(
                        _first.Guild,
                        _first.Name,
                        _first.User,
                        totalAfterRead?.Invoke(read) ?? 100
                    )
                );
            })
            .Returns(CustomCommandSql.FoldUsesName, new CompactionSql.Folded(1, 4));

    private Task<Fin<int>> RunInASpan() =>
        this._env.Run(
            Telemetry<GrimoireRuntime>.Span(
                Operation.Event("probe", None),
                Compact<GrimoireRuntime>
                    .Batch(UsageLedger.Value, TestEnv.Start - UsageLedger.Value.Kept, None)
                    .Map(batch => batch.Folded)
            )
        );

    [Fact]
    public async Task TheWorker_FoldsWhatIs366DaysOld()
    {
        this._env.Database.Returns<CustomCommandSql.Candidate>(
            CustomCommandSql.CompactionCandidatesName
        );

        await new UsageCompaction(this._env.Env).RunTickAsync(CancellationToken.None);

        ModerationFixture
            .Value(this._env.Database.Calls.Single().Parameters!, "Cutoff")
            .ShouldBe(TestEnv.Start.AddDays(-366));
    }

    [Fact]
    public async Task ACommittedBatch_IsCountedAsRowsAndKeys_AndTaggedMatched()
    {
        this.Ledger();

        (await this.RunInASpan().ShouldSucceed()).ShouldBe(1);

        this._env.Telemetry.Added.Filter(added =>
                added.Counter == Counter.CustomCommandUsageCompacted
            )
            .Map(added =>
                (
                    added.Amount,
                    (string)
                        added
                            .Tags.Find(CustomCommandTelemetry.CustomCommandCompactedKind)
                            .IfNone("")
                )
            )
            .ShouldBe([(4L, "rows"), (1L, "keys")]);
        this._env.Telemetry.Spans.Last()
            .Tagged.Find(CustomCommandTelemetry.CustomCommandCompactionCheck)
            .ShouldBe(Some((object)"matched"));
    }

    [Fact]
    public async Task AMismatch_AlertsInTheLedgersWords_AndTagsTheCheckMismatched()
    {
        this.Ledger(read => read == 2 ? 99 : 100);

        (await this.RunInASpan()).ShouldFail();

        this._env.Alerts.Sent.Single()
            .Message.ShouldBe(
                "Command usage compaction changed the totals of 1 member command(s) by -1 in all; "
                    + "the batch was rolled back."
            );
        this._env.Telemetry.Spans.Last()
            .Tagged.Find(CustomCommandTelemetry.CustomCommandCompactionCheck)
            .ShouldBe(Some((object)"mismatched"));
    }
}

/// <summary>Where the compaction stands between ticks.</summary>
public sealed class CompactionStateTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan _day = TimeSpan.FromDays(1);
    private static readonly TimeSpan _kept = TimeSpan.FromDays(30);
    private static readonly CompactionState<int>.Running _run = new(
        _now.AddDays(-31),
        _now.AddHours(-3),
        None
    );

    [Fact]
    public void NeverRun_StartsARun_AtNowMinusKept_FromTheFirstKey() =>
        CompactionState<int>
            .Initial.Current(_now, _day, _kept)
            .ShouldBe(Some(new CompactionState<int>.Running(_now - _kept, _now, None)));

    [Fact]
    public void RunWithinTheDay_StartsNothing() =>
        new CompactionState<int>.Idle(Some(_now.AddHours(-23)))
            .Current(_now, _day, _kept)
            .ShouldBe(None);

    [Fact]
    public void RunADayAgo_StartsARun() =>
        new CompactionState<int>.Idle(Some(_now - _day))
            .Current(_now, _day, _kept)
            .IsSome.ShouldBeTrue();

    [Fact]
    public void ARunUnderWay_GoesOn_WithItsOwnCutoff() =>
        _run.Current(_now, _day, _kept).ShouldBe(Some(_run));

    [Fact]
    public void ABatchThatReadKeys_GoesOnAfterItsLastKey() =>
        CompactionState<int>
            .After(_run, new CompactionBatch<int>(5, Some(42)))
            .ShouldBe(_run with { Cursor = Some(42) });

    [Fact]
    public void ABatchThatReadNoKey_EndsTheRun_AtItsStart() =>
        CompactionState<int>
            .After(_run, new CompactionBatch<int>(0, None))
            .ShouldBe(new CompactionState<int>.Idle(Some(_run.Started)));
}
