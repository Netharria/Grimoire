// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Leveling.Leaderboard;
using Grimoire.Functional.Data;
using Grimoire.Functional.Effects;
using LanguageExt;
using static LanguageExt.Prelude;

namespace Grimoire.IntegrationTests.Database.Dapper;

/// <summary><c>LeaderboardSql</c>: the count and rank, the page with its names, and the refresh.</summary>
[Collection(TestCollections.Database)]
public sealed class LeaderboardSqlTests(GrimoireCoreFactory factory) : IAsyncLifetime
{
    private static readonly GuildId _guild = new(1UL);
    private static readonly GuildId _otherGuild = new(2UL);
    private static readonly DateTimeOffset _at = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    private DatabaseTestEnv _env = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await factory.ResetDatabase();
        this._env = new DatabaseTestEnv(factory.ConnectionString);
        await Refresh();
    }

    public async ValueTask DisposeAsync()
    {
        await factory.ResetDatabase();
        await Refresh();
        await this._env.DisposeAsync();
    }

    private Task<int> Write(string sql, object parameters) =>
        this
            ._env.Run(Db<DatabaseRuntime>.Execute(Sql.Write("Test.Seed", sql, parameters)), Token)
            .ShouldSucceed();

    private Task<int> Xp(ulong user, long xp, GuildId? guild = null) =>
        Write(
            """
            INSERT INTO "XpHistory" ("GuildId", "UserId", "At", "Type", "Xp")
            VALUES (@Guild, @User, @At, 'Earned', @Xp)
            """,
            new
            {
                Guild = (long)(guild ?? _guild).Value,
                User = (long)user,
                At = _at,
                Xp = xp,
            }
        );

    private Task<int> Username(ulong user, string name, int minutes = 0) =>
        Write(
            """
            INSERT INTO "UsernameHistory" ("UserId", "Username", "Timestamp") VALUES (@User, @Name, @At)
            """,
            new
            {
                User = (long)user,
                Name = name,
                At = _at.AddMinutes(minutes),
            }
        );

    private Task<int> DisplayName(
        ulong user,
        string? name,
        int minutes = 0,
        GuildId? guild = null
    ) =>
        Write(
            """
            INSERT INTO "ServerDisplayNameHistory" ("UserId", "GuildId", "DisplayName", "Timestamp")
            VALUES (@User, @Guild, @Name, @At)
            """,
            new
            {
                User = (long)user,
                Guild = (long)(guild ?? _guild).Value,
                Name = name,
                At = _at.AddMinutes(minutes),
            }
        );

    private Task<int> Refresh() =>
        this._env.Run(Db<DatabaseRuntime>.Execute(LeaderboardSql.Refresh()), Token).ShouldSucceed();

    private Task<LeaderboardSql.Position> Find(ulong? user = null, GuildId? guild = null) =>
        this
            ._env.Run(
                Db<DatabaseRuntime>.QuerySingle<LeaderboardSql.Position>(
                    LeaderboardSql.Find(
                        guild ?? _guild,
                        user is { } id ? Some(new UserId(id)) : None
                    )
                ),
                Token
            )
            .ShouldSucceed();

    private Task<Seq<LeaderboardSql.Row>> Page(long first = 1, int count = 15) =>
        this
            ._env.Run(
                Db<DatabaseRuntime>.Query<LeaderboardSql.Row>(
                    LeaderboardSql.Page(_guild, first, count)
                ),
                Token
            )
            .ShouldSucceed();

    [Fact]
    public async Task Find_CountsTheGuildsRankedMembers_AndRanksTheUser()
    {
        await Xp(1, 100);
        await Xp(2, 300);
        await Xp(3, 200);
        await Xp(4, 999, _otherGuild);
        var before = DateTimeOffset.UtcNow.AddSeconds(-5);
        await Refresh();

        var found = await Find(3);
        (found with { RefreshedAt = null }).ShouldBe(new LeaderboardSql.Position(3, 2, null));
        found
            .RefreshedAt.ShouldNotBeNull()
            .ShouldBeInRange(before, DateTimeOffset.UtcNow.AddSeconds(5));
    }

    [Fact]
    public async Task Find_WithNoUser_OrAnUnrankedOne_HasNoRank()
    {
        await Xp(1, 100);
        await Xp(4, 999, _otherGuild);
        await Refresh();

        (await Find()).Rank.ShouldBeNull();
        (await Find()).Total.ShouldBe(1);
        (await Find(4)).Rank.ShouldBeNull();
    }

    [Fact]
    public async Task Find_InAGuildWithNoXp_CountsZero() =>
        (await Find(1)).ShouldBe(new LeaderboardSql.Position(0, null, null));

    [Fact]
    public async Task Page_ReturnsTheRanksAskedFor_InOrder()
    {
        for (var user = 1UL; user <= 20; user++)
            await Xp(user, (long)user * 10);
        await Refresh();

        var page = await Page(6);

        page.Map(row => row.Rank)
            .ShouldBe(toSeq(Enumerable.Range(6, 15).Select(rank => (long)rank)));
        page.Head.Map(row => (row.User, row.Xp)).ShouldBe(Some((new UserId(15), 150L)));
    }

    [Fact]
    public async Task Page_CarriesTheNewestNames_FromThisGuildOnly()
    {
        await Xp(1, 300);
        await Xp(2, 200);
        await Xp(3, 100);
        await Username(1, "old", -5);
        await Username(1, "alice");
        await DisplayName(1, "Old Name", -5);
        await DisplayName(1, "Alice");
        await DisplayName(1, "Elsewhere", 5, _otherGuild);
        await Username(2, "bob");
        await DisplayName(3, "Carol", guild: _otherGuild);
        await Refresh();

        (await Page())
            .Map(row => (row.DisplayName, row.Username))
            .ShouldBe([("Alice", "alice"), (null, "bob"), (null, null)]);
    }

    [Fact]
    public async Task Page_ReadsTheNamesNow_NotAtTheRefresh()
    {
        await Xp(1, 100);
        await Username(1, "before");
        await Refresh();

        await Username(1, "after", 5);

        (await Page()).Single().Username.ShouldBe("after");
    }

    [Fact]
    public async Task Refresh_PicksUpNewXp_AndLeavesOutZero()
    {
        await Xp(1, 100);
        await Refresh();
        await Xp(2, 50);
        await Write(
            """
            INSERT INTO "XpHistory" ("GuildId", "UserId", "At", "Type", "Xp", "AwarderId")
            VALUES (@Guild, 1, @At, 'Reclaimed', -100, 9)
            """,
            new { Guild = (long)_guild.Value, At = _at.AddMinutes(1) }
        );

        await Refresh();

        (await Page()).Map(row => row.User).ShouldBe([new UserId(2)]);
    }
}
