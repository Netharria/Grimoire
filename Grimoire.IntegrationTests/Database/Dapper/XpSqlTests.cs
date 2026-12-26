// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Data;
using Grimoire.Features.Leveling;
using Grimoire.Features.Leveling.Gain;
using Grimoire.Features.Shared.Compaction;
using Grimoire.Functional.Data;
using Grimoire.Functional.Effects;
using LanguageExt;
using static LanguageExt.Prelude;

namespace Grimoire.IntegrationTests.Database.Dapper;

/// <summary><c>XpSql</c>: the earn with its stored cooldown, and the compaction statements.</summary>
[Collection(TestCollections.Database)]
public sealed class XpSqlTests(GrimoireCoreFactory factory) : IAsyncLifetime
{
    private static readonly GuildId _guild = new(1UL);
    private static readonly GuildId _otherGuild = new(2UL);
    private static readonly UserId _member = new(40UL);
    private static readonly UserId _other = new(41UL);
    private static readonly DateTimeOffset _now = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _cutoff = _now.AddDays(-30);
    private static readonly TimeSpan _cooldown = TimeSpan.FromMinutes(3);

    private DatabaseTestEnv _env = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await factory.ResetDatabase();
        this._env = new DatabaseTestEnv(factory.ConnectionString);
    }

    public async ValueTask DisposeAsync()
    {
        await this._env.DisposeAsync();
        await factory.ResetDatabase();
    }

    private Task<XpSql.Earning> Earn(
        DateTimeOffset at,
        long xp = 5,
        UserId? user = null,
        GuildId? guild = null
    ) =>
        this
            ._env.Run(
                Db<DatabaseRuntime>.WriteReturning<XpSql.Earning>(
                    XpSql.Earn(
                        new XpEntry.Earned(
                            guild ?? _guild,
                            user ?? _member,
                            at,
                            PositiveXpAmount.Create(xp).ShouldSucceed()
                        ),
                        at - _cooldown
                    )
                ),
                Token
            )
            .ShouldSucceed();

    private Task<int> Insert(
        string type,
        DateTimeOffset at,
        long xp,
        UserId? user = null,
        GuildId? guild = null,
        ulong? awarder = null
    ) =>
        this
            ._env.Run(
                Db<DatabaseRuntime>.Execute(
                    Sql.Write(
                        "Test.Insert",
                        """
                        INSERT INTO "XpHistory" ("GuildId", "UserId", "At", "Type", "Xp", "AwarderId")
                        VALUES (@Guild, @User, @At, @Type, @Xp, @Awarder)
                        """,
                        new
                        {
                            Guild = (long)(guild ?? _guild).Value,
                            User = (long)(user ?? _member).Value,
                            At = at,
                            Type = type,
                            Xp = xp,
                            Awarder = (long?)awarder,
                        }
                    )
                ),
                Token
            )
            .ShouldSucceed();

    private Task<Seq<(string Type, long Xp, DateTimeOffset At)>> Rows(UserId? user = null) =>
        this
            ._env.Run(
                Db<DatabaseRuntime>.Query<(string, long, DateTimeOffset)>(
                    Sql.Read(
                        "Test.Rows",
                        """
                        SELECT "Type", "Xp", "At" FROM "XpHistory"
                        WHERE "GuildId" = @Guild AND "UserId" = @User ORDER BY "At", "Type"
                        """,
                        new { Guild = (long)_guild.Value, User = (long)(user ?? _member).Value }
                    )
                ),
                Token
            )
            .ShouldSucceed();

    private Task<Seq<XpSql.Candidate>> Candidates(int batch = 200, XpMember? after = null) =>
        this
            ._env.Run(
                Db<DatabaseRuntime>.Query<XpSql.Candidate>(
                    XpSql.CompactionCandidates(_cutoff, Optional(after), batch)
                ),
                Token
            )
            .ShouldSucceed();

    private Task<Seq<XpSql.MemberTotal>> Totals(params XpMember[] members) =>
        this
            ._env.Run(
                Db<DatabaseRuntime>.Query<XpSql.MemberTotal>(XpSql.Totals(toSeq(members))),
                Token
            )
            .ShouldSucceed();

    private Task<CompactionSql.Folded> Fold(params XpMember[] members) =>
        this
            ._env.Run(
                Db<DatabaseRuntime>.WriteReturning<CompactionSql.Folded>(
                    XpSql.Fold(toSeq(members), _cutoff)
                ),
                Token
            )
            .ShouldSucceed();

    private static XpMember Member(UserId? user = null, GuildId? guild = null) =>
        new(guild ?? _guild, user ?? _member);

    [Fact]
    public async Task Earn_RecordsTheEntry_AndReturnsTheTotalBefore()
    {
        await this.Insert("Awarded", _now.AddDays(-1), 100, awarder: 9);

        (await this.Earn(_now)).ShouldBe(new XpSql.Earning(100, true));

        (await this.Rows()).Last().ShouldBe(("Earned", 5L, _now));
    }

    [Fact]
    public async Task Earn_WithNoHistory_StartsFromZero() =>
        (await this.Earn(_now)).ShouldBe(new XpSql.Earning(0, true));

    [Fact]
    public async Task Earn_DuringTheStoredCooldown_WritesNothing()
    {
        await this.Earn(_now);

        (await this.Earn(_now.AddSeconds(30))).ShouldBe(new XpSql.Earning(5, false));
        (await this.Rows()).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Earn_AfterTheCooldown_EarnsAgain()
    {
        await this.Earn(_now);

        (await this.Earn(_now + _cooldown)).ShouldBe(new XpSql.Earning(5, true));
    }

    [Fact]
    public async Task Earn_AtTheSameMoment_WritesNothing_InsteadOfFailing()
    {
        await this.Insert("Awarded", _now, 50, awarder: 9);

        (await this.Earn(_now)).Earned.ShouldBeFalse();
    }

    [Fact]
    public async Task Earn_IgnoresOtherMembersAndGuilds()
    {
        await this.Earn(_now, user: _other);
        await this.Earn(_now, guild: _otherGuild);

        (await this.Earn(_now)).ShouldBe(new XpSql.Earning(0, true));
    }

    /// <summary>An award isn't an earn: it neither counts as the cooldown nor is skipped in the total.</summary>
    [Fact]
    public async Task Earn_AfterAnAward_IsNotCooling()
    {
        await this.Insert("Awarded", _now.AddSeconds(-10), 50, awarder: 9);

        (await this.Earn(_now)).ShouldBe(new XpSql.Earning(50, true));
    }

    [Fact]
    public async Task CompactionCandidates_AreMembersWithTwoFoldableEntriesBeforeTheCutoff()
    {
        await this.Insert("Earned", _cutoff.AddDays(-2), 5);
        await this.Insert("EarnedCompacted", _cutoff.AddDays(-5), 50);
        await this.Insert("Earned", _cutoff.AddDays(-2), 5, _other);
        await this.Insert("Awarded", _cutoff.AddDays(-3), 5, _other, awarder: 9);
        await this.Insert("Migrated", _cutoff.AddDays(-4), 5, _other);
        await this.Insert("Earned", _cutoff.AddDays(1), 5, _other);

        (await this.Candidates()).ShouldBe([new XpSql.Candidate(_guild, _member)]);
    }

    [Fact]
    public async Task CompactionCandidates_AreAtMostTheBatch()
    {
        foreach (var user in Enumerable.Range(50, 5).Select(id => new UserId((ulong)id)))
        {
            await this.Insert("Earned", _cutoff.AddDays(-2), 5, user);
            await this.Insert("Earned", _cutoff.AddDays(-3), 5, user);
        }

        (await this.Candidates(3))
            .Map(candidate => candidate.User.Value)
            .ShouldBe([50UL, 51UL, 52UL]);
    }

    [Fact]
    public async Task CompactionCandidates_StartAfterTheCursor_InKeyOrder()
    {
        var otherGuild = new GuildId(_guild.Value + 1);
        foreach (var user in Enumerable.Range(50, 3).Select(id => new UserId((ulong)id)))
        {
            await this.Insert("Earned", _cutoff.AddDays(-2), 5, user);
            await this.Insert("Earned", _cutoff.AddDays(-3), 5, user);
            await this.Insert("Earned", _cutoff.AddDays(-2), 5, user, guild: otherGuild);
            await this.Insert("Earned", _cutoff.AddDays(-3), 5, user, guild: otherGuild);
        }

        (await this.Candidates(after: new XpMember(_guild, new UserId(51))))
            .Map(candidate => (candidate.User.Value, candidate.Guild))
            .ShouldBe([(51UL, otherGuild), (52UL, _guild), (52UL, otherGuild)]);
    }

    [Fact]
    public async Task Totals_SumEveryType_PerMember()
    {
        await this.Insert("Earned", _now, 5);
        await this.Insert("Awarded", _now.AddSeconds(1), 100, awarder: 9);
        await this.Insert("Reclaimed", _now.AddSeconds(2), -30, awarder: 9);
        await this.Insert("Earned", _now, 7, _other);

        (await this.Totals(Member(), Member(_other), Member(new UserId(99))))
            .OrderBy(total => total.User.Value)
            .ShouldBe([
                new XpSql.MemberTotal(_guild, _member, 75),
                new XpSql.MemberTotal(_guild, _other, 7),
            ]);
    }

    [Fact]
    public async Task Fold_ReplacesOldEarnedEntries_WithOneAtTheNewest_AndKeepsTheTotal()
    {
        await this.Insert("EarnedCompacted", _cutoff.AddDays(-40), 500);
        await this.Insert("Earned", _cutoff.AddDays(-3), 5);
        await this.Insert("Earned", _cutoff.AddDays(-2), 5);
        await this.Insert("Awarded", _cutoff.AddDays(-4), 100, awarder: 9);
        await this.Insert("Migrated", _cutoff.AddDays(-50), 7);
        await this.Insert("Earned", _cutoff, 5);
        var before = await this.Totals(Member());

        (await this.Fold(Member())).ShouldBe(new CompactionSql.Folded(1, 3));

        (await this.Totals(Member())).ShouldBe(before);
        (await this.Rows()).ShouldBe([
            ("Migrated", 7L, _cutoff.AddDays(-50)),
            ("Awarded", 100L, _cutoff.AddDays(-4)),
            ("EarnedCompacted", 510L, _cutoff.AddDays(-2)),
            ("Earned", 5L, _cutoff),
        ]);
    }

    [Fact]
    public async Task Fold_TouchesOnlyTheMembersGiven()
    {
        await this.Insert("Earned", _cutoff.AddDays(-3), 5);
        await this.Insert("Earned", _cutoff.AddDays(-2), 5);
        await this.Insert("Earned", _cutoff.AddDays(-3), 5, _other);
        await this.Insert("Earned", _cutoff.AddDays(-2), 5, _other);

        await this.Fold(Member());

        (await this.Rows(_other)).Count.ShouldBe(2);
    }

    [Fact]
    public async Task Fold_Twice_FoldsNothingTheSecondTime()
    {
        await this.Insert("Earned", _cutoff.AddDays(-3), 5);
        await this.Insert("Earned", _cutoff.AddDays(-2), 5);
        await this.Fold(Member());

        (await this.Candidates()).ShouldBeEmpty();
    }

    /// <summary>
    ///     The batch's reads run at RepeatableRead: an earn committed from another connection between the two reads
    ///     doesn't change the totals the check compares.
    /// </summary>
    [Fact]
    public async Task AnEarnDuringTheBatch_DoesNotChangeItsTotals()
    {
        await this.Insert("Earned", _cutoff.AddDays(-3), 5);
        await this.Insert("Earned", _cutoff.AddDays(-2), 5);
        var members = toSeq([Member()]);
        await using var other = new DatabaseTestEnv(factory.ConnectionString);

        var (before, after) = await this
            ._env.Run(
                Db<DatabaseRuntime>.Transaction(
                    session =>
                        from first in session.Query<XpSql.MemberTotal>(XpSql.Totals(members))
                        from _ in IO.liftAsync(() =>
                            other.Run(
                                Db<DatabaseRuntime>.WriteReturning<XpSql.Earning>(
                                    XpSql.Earn(
                                        new XpEntry.Earned(
                                            _guild,
                                            _member,
                                            _now,
                                            PositiveXpAmount.Create(5).ShouldSucceed()
                                        ),
                                        _now - _cooldown
                                    )
                                ),
                                Token
                            )
                        )
                        from __ in session.QuerySingle<CompactionSql.Folded>(
                            XpSql.Fold(members, _cutoff)
                        )
                        from second in session.Query<XpSql.MemberTotal>(XpSql.Totals(members))
                        select (first, second),
                    IsolationLevel.RepeatableRead
                ),
                Token
            )
            .ShouldSucceed();

        after.ShouldBe(before);
        (await this.Totals(Member())).Single().Total.ShouldBe(15);
    }

    /// <summary>A transaction whose body fails after the fold leaves every row in place.</summary>
    [Fact]
    public async Task AFailedBatch_RollsBackTheFold()
    {
        await this.Insert("Earned", _cutoff.AddDays(-3), 5);
        await this.Insert("Earned", _cutoff.AddDays(-2), 5);
        var members = toSeq([Member()]);

        (
            await this._env.Run(
                Db<DatabaseRuntime>.Transaction(
                    session =>
                        from _ in session.QuerySingle<CompactionSql.Folded>(
                            XpSql.Fold(members, _cutoff)
                        )
                        from failed in IO.fail<Unit>(Error.New("mismatch"))
                        select failed,
                    IsolationLevel.RepeatableRead
                ),
                Token
            )
        ).ShouldFail();

        (await this.Rows()).Count.ShouldBe(2);
    }

    private Task<long> Total(UserId? user = null, GuildId? guild = null) =>
        this
            ._env.Run(
                Db<DatabaseRuntime>.QuerySingle<long>(
                    XpSql.Total(guild ?? _guild, user ?? _member)
                ),
                Token
            )
            .ShouldSucceed();

    private Task<XpSql.Awarding> Award(DateTimeOffset at, long xp, ulong moderator = 9) =>
        this
            ._env.Run(
                Db<DatabaseRuntime>.WriteReturning<XpSql.Awarding>(
                    XpSql.Award(
                        new XpEntry.Awarded(
                            _guild,
                            _member,
                            at,
                            PositiveXpAmount.Create(xp).ShouldSucceed(),
                            new ModeratorId(moderator)
                        )
                    )
                ),
                Token
            )
            .ShouldSucceed();

    private Task<long> Reclaim(DateTimeOffset at, long? amount, ModerationActor? actor = null) =>
        this
            ._env.Run(
                Db<DatabaseRuntime>.Transaction(session =>
                    from _ in session.Execute(XpSql.ReclaimLock(_guild, _member))
                    from taken in session.QuerySingle<long>(
                        XpSql.Reclaim(
                            _guild,
                            _member,
                            amount is { } limit
                                ? Some(PositiveXpAmount.Create(limit).ShouldSucceed())
                                : None,
                            at,
                            actor ?? new ModerationActor.Moderator(new ModeratorId(9))
                        )
                    )
                    select taken
                ),
                Token
            )
            .ShouldSucceed();

    private Task<Seq<(string Type, long Xp, long? Awarder)>> Adjustments() =>
        this
            ._env.Run(
                Db<DatabaseRuntime>.Query<(string, long, long?)>(
                    Sql.Read(
                        "Test.Adjustments",
                        """
                        SELECT "Type", "Xp", "AwarderId" FROM "XpHistory"
                        WHERE "GuildId" = @Guild AND "UserId" = @User AND "Type" IN ('Awarded', 'Reclaimed') ORDER BY "At"
                        """,
                        new { Guild = (long)_guild.Value, User = (long)_member.Value }
                    )
                ),
                Token
            )
            .ShouldSucceed();

    [Fact]
    public async Task Total_SumsEveryType_InTheGuildOnly()
    {
        await this.Insert("Earned", _now.AddDays(-2), 10);
        await this.Insert("Awarded", _now.AddDays(-1), 100, awarder: 9);
        await this.Insert("Reclaimed", _now, -30, awarder: 9);
        await this.Insert("Earned", _now, 1000, guild: _otherGuild);

        (await this.Total()).ShouldBe(80);
    }

    [Fact]
    public async Task Total_WithNoRows_IsZero() => (await this.Total()).ShouldBe(0);

    [Fact]
    public async Task Award_RecordsTheEntryAndTheModerator_AndReturnsTheTotalBefore()
    {
        await this.Insert("Earned", _now.AddDays(-1), 40);

        (await this.Award(_now, 25)).ShouldBe(new XpSql.Awarding(40, true));

        (await this.Adjustments()).ShouldBe([("Awarded", 25L, 9L)]);
        (await this.Total()).ShouldBe(65);
    }

    [Fact]
    public async Task Award_AtTheSameMomentAsAnotherEntry_WritesNothing_InsteadOfFailing()
    {
        await this.Insert("Earned", _now, 40);

        (await this.Award(_now, 25)).ShouldBe(new XpSql.Awarding(40, false));
        (await this.Total()).ShouldBe(40);
    }

    [Fact]
    public async Task Reclaim_AnAmount_TakesIt_AndStoresTheModerator()
    {
        await this.Insert("Earned", _now.AddDays(-1), 50);

        (await this.Reclaim(_now, 20)).ShouldBe(20);

        (await this.Adjustments()).ShouldBe([("Reclaimed", -20L, 9L)]);
        (await this.Total()).ShouldBe(30);
    }

    [Fact]
    public async Task Reclaim_MoreThanTheyHave_TakesOnlyWhatTheyHave()
    {
        await this.Insert("Earned", _now.AddDays(-1), 50);

        (await this.Reclaim(_now, 80)).ShouldBe(50);
        (await this.Total()).ShouldBe(0);
    }

    [Fact]
    public async Task Reclaim_All_TakesEverything()
    {
        await this.Insert("Earned", _now.AddDays(-2), 50);
        await this.Insert("Awarded", _now.AddDays(-1), 25, awarder: 9);

        (await this.Reclaim(_now, null)).ShouldBe(75);
        (await this.Total()).ShouldBe(0);
    }

    [Fact]
    public async Task Reclaim_FromNoXp_WritesNothing_AndReturnsZero()
    {
        (await this.Reclaim(_now, null)).ShouldBe(0);
        (await this.Adjustments()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Reclaim_BySystem_StoresNoModerator()
    {
        await this.Insert("Earned", _now.AddDays(-1), 50);

        await this.Reclaim(_now, 10, new ModerationActor.System());

        (await this.Adjustments()).ShouldBe([("Reclaimed", -10L, null)]);
    }

    [Fact]
    public async Task TwoReclaimsAtOnce_TakeTheTotalOnce()
    {
        await this.Insert("Earned", _now.AddDays(-1), 50);

        var taken = await Task.WhenAll(
            this.Reclaim(_now, null),
            this.Reclaim(_now.AddSeconds(1), null)
        );

        taken.Sum().ShouldBe(50);
        taken.ShouldContain(0);
        (await this.Total()).ShouldBe(0);
    }
}
