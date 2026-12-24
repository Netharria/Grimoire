// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.UserLogging;
using Grimoire.Features.Shared.Compaction;
using Grimoire.Functional.Data;
using Grimoire.Functional.Effects;
using LanguageExt;
using static LanguageExt.Prelude;

namespace Grimoire.IntegrationTests.Database.Dapper;

/// <summary>
///     <c>CustomCommandSql</c>: the catalog read, the version picker's reads, the save race, forget, uses and the usage
///     fold.
/// </summary>
[Collection(TestCollections.Database)]
public sealed class CustomCommandSqlTests(GrimoireCoreFactory factory) : IAsyncLifetime
{
    private static readonly GuildId _guild = new(1UL);
    private static readonly GuildId _otherGuild = new(2UL);
    private static readonly UserId _user = new(40UL);
    private static readonly UserId _other = new(41UL);
    private static readonly RoleId _role = new(70UL);
    private static readonly DateTimeOffset _at = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    private DatabaseTestEnv _env = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await factory.ResetDatabase();
        this._env = new DatabaseTestEnv(factory.ConnectionString);
    }

    public async ValueTask DisposeAsync()
    {
        await factory.ResetDatabase();
        await this._env.DisposeAsync();
    }

    private static CustomCommandName Name(string name) =>
        CustomCommandName.Create(name).ShouldSucceed();

    private static LearnedCommand Command(
        string name,
        string content,
        DateTimeOffset at,
        CommandAccess? access = null,
        CommandFormat? format = null
    ) =>
        new(
            Name(name),
            format ?? CommandFormat.PlainText,
            CustomCommandContent.Create(content, ContentLimit.Embed).ShouldSucceed(),
            access ?? CommandAccess.Everyone,
            new ModerationActor.Moderator(new ModeratorId(7UL)),
            at
        );

    private Task<CustomCommandSql.Saving> Save(
        LearnedCommand command,
        SaveBasis? basis = null,
        GuildId? guild = null
    ) =>
        this
            ._env.Run(
                Db<DatabaseRuntime>.WriteReturning<CustomCommandSql.Saving>(
                    CustomCommandSql.Save(guild ?? _guild, command, basis ?? SaveBasis.Anything)
                ),
                Token
            )
            .ShouldSucceed();

    private async Task<Seq<LearnedCommand>> Current(GuildId? guild = null) =>
        (
            await this
                ._env.Run(
                    Db<DatabaseRuntime>.Query<CustomCommandSql.CommandRow>(
                        CustomCommandSql.Current(guild ?? _guild)
                    ),
                    Token
                )
                .ShouldSucceed()
        ).Map(row => row.ToCommand());

    private Task<int> Use(string name, UserId user, DateTimeOffset at, GuildId? guild = null) =>
        this
            ._env.Run(
                Db<DatabaseRuntime>.Execute(
                    CustomCommandSql.RecordUse(new UsageKey(guild ?? _guild, Name(name), user), at)
                ),
                Token
            )
            .ShouldSucceed();

    private Task<CustomCommandSql.StatsRow> Stats(string name) =>
        this
            ._env.Run(
                Db<DatabaseRuntime>.QuerySingle<CustomCommandSql.StatsRow>(
                    CustomCommandSql.Stats(_guild, Name(name), _at)
                ),
                Token
            )
            .ShouldSucceed();

    [Fact]
    public async Task Current_IsTheNewestVersionPerName_WithItsRoles()
    {
        await this.Save(Command("hello", "old", _at.AddDays(-1), new CommandAccess([_role], [])));
        await this.Save(
            Command(
                "hello",
                "new",
                _at,
                new CommandAccess([], [_role]),
                new CommandFormat.Embed(
                    Some(CustomCommandEmbedColor.Create("9B59B6").ShouldSucceed())
                )
            )
        );
        await this.Save(Command("bye", "elsewhere", _at), guild: _otherGuild);

        var command = (await this.Current()).ShouldHaveSingleItem();

        command.Content.Value.ShouldBe("new");
        command.Access.ShouldBe(new CommandAccess([], [_role]));
        command.Format.ShouldBeOfType<CommandFormat.Embed>().Colour.IsSome.ShouldBeTrue();
        command.Author.ShouldBe(new ModerationActor.Moderator(new ModeratorId(7UL)));
    }

    [Fact]
    public async Task Save_SaysWhetherTheNameExisted()
    {
        (await this.Save(Command("hello", "a", _at.AddMinutes(-1)))).ShouldBe(
            new CustomCommandSql.Saving(true, null, 0)
        );

        var second = await this.Save(
            Command("hello", "b", _at, new CommandAccess([_role], [new RoleId(71UL)]))
        );

        second.Saved.ShouldBeTrue();
        second.Existed.ShouldBeTrue();
        second.Roles.ShouldBe(2);
    }

    [Fact]
    public async Task Save_BasedOnAStaleVersion_SavesNothing_AndReturnsTheNewest()
    {
        var first = _at.AddMinutes(-2);
        await this.Save(Command("hello", "a", first));
        await this.Save(Command("hello", "b", _at.AddMinutes(-1)));

        var stale = await this.Save(Command("hello", "c", _at), new SaveBasis.Newest(Some(first)));

        stale.Saved.ShouldBeFalse();
        stale.Newest.ShouldBe(_at.AddMinutes(-1));
        (await this.Current()).ShouldHaveSingleItem().Content.Value.ShouldBe("b");
    }

    [Fact]
    public async Task Save_OfANewName_BasedOnNone_Saves_ButNotOnceItExists()
    {
        (
            await this.Save(Command("hello", "a", _at.AddMinutes(-1)), new SaveBasis.Newest(None))
        ).Saved.ShouldBeTrue();
        (
            await this.Save(Command("hello", "b", _at), new SaveBasis.Newest(None))
        ).Saved.ShouldBeFalse();
    }

    [Fact]
    public async Task Forget_DeletesEveryVersionAndUse_OfThatNameOnly()
    {
        await this.Save(Command("hello", "a", _at.AddMinutes(-1), new CommandAccess([_role], [])));
        await this.Save(Command("hello", "b", _at));
        await this.Save(Command("bye", "c", _at));
        await this.Use("hello", _user, _at);
        await this.Use("bye", _user, _at);

        (
            await this
                ._env.Run(
                    Db<DatabaseRuntime>.WriteReturning<int>(
                        CustomCommandSql.Forget(_guild, Name("hello"))
                    ),
                    Token
                )
                .ShouldSucceed()
        ).ShouldBe(2);

        (await this.Current()).ShouldHaveSingleItem().Name.ShouldBe(Name("bye"));
        (await this.Stats("hello")).Total.ShouldBe(0);
        (await this.Stats("bye")).Total.ShouldBe(1);
    }

    [Fact]
    public async Task RecordUse_TheSameMicrosecondTwice_IsOneRow_AndAnOffsetTimeIsStoredInUtc()
    {
        var local = _at.ToOffset(TimeSpan.FromHours(-5)).AddTicks(3);

        (await this.Use("hello", _user, local)).ShouldBe(1);
        (await this.Use("hello", _user, local.AddTicks(1))).ShouldBe(0);

        (await this.Stats("hello")).LastUsed.ShouldBe(_at);
    }

    [Fact]
    public async Task Stats_SumUses_ByPeriod()
    {
        await this.Use("hello", _user, _at.AddDays(-400));
        await this.Use("hello", _user, _at.AddDays(-100));
        await this.Use("hello", _other, _at.AddDays(-1));
        await this
            ._env.Run(
                Db<DatabaseRuntime>.Execute(
                    Sql.Write(
                        "Test.Seed",
                        """UPDATE "CustomCommandUsages" SET "Uses" = 5 WHERE "UsedAt" < @Old""",
                        new { Old = _at.AddDays(-300) }
                    )
                ),
                Token
            )
            .ShouldSucceed();

        (await this.Stats("hello")).ShouldBe(
            new CustomCommandSql.StatsRow(7, 1, 2, _at.AddDays(-1))
        );
    }

    [Fact]
    public async Task Ranking_SumsUses_WithTheNewestNames()
    {
        await this.Use("hello", _user, _at.AddDays(-2));
        await this.Use("hello", _user, _at.AddDays(-1));
        await this.Use("hello", _other, _at);
        await this
            ._env.Run(
                Db<DatabaseRuntime>.Execute(
                    Sql.Write(
                        "Test.Seed",
                        """INSERT INTO "UsernameHistory" ("UserId", "Username", "Timestamp") VALUES (@User, 'mara', @At)""",
                        new { User = (long)_user.Value, At = _at }
                    )
                ),
                Token
            )
            .ShouldSucceed();

        var rows = await this
            ._env.Run(
                Db<DatabaseRuntime>.Query<CustomCommandSql.RankingRow>(
                    CustomCommandSql.Ranking(_guild, Name("hello"), 15)
                ),
                Token
            )
            .ShouldSucceed();

        rows.ShouldBe([
            new CustomCommandSql.RankingRow(_user, 2, 3, null, "mara"),
            new CustomCommandSql.RankingRow(_other, 1, 3, null, null),
        ]);
    }

    /// <summary>A name's stats and ranking count only its own uses in its own guild.</summary>
    [Fact]
    public async Task StatsAndRanking_CountOnlyThatNameInThatGuild()
    {
        await this.Use("hello", _user, _at.AddDays(-1));
        await this.Use("hello", _other, _at, _otherGuild);
        await this.Use("bye", _other, _at);

        (await this.Stats("hello")).ShouldBe(
            new CustomCommandSql.StatsRow(1, 1, 1, _at.AddDays(-1))
        );
        (
            await this
                ._env.Run(
                    Db<DatabaseRuntime>.Query<CustomCommandSql.RankingRow>(
                        CustomCommandSql.Ranking(_guild, Name("hello"), 15)
                    ),
                    Token
                )
                .ShouldSucceed()
        ).ShouldBe([new CustomCommandSql.RankingRow(_user, 1, 1, null, null)]);
    }

    [Fact]
    public async Task Overall_SumsUsesPerName()
    {
        await this.Use("a", _user, _at.AddDays(-1));
        await this.Use("a", _other, _at);
        await this.Use("b", _user, _at);
        await this.Use("c", _user, _at, _otherGuild);

        (
            await this
                ._env.Run(
                    Db<DatabaseRuntime>.Query<CustomCommandSql.OverallRow>(
                        CustomCommandSql.Overall(_guild)
                    ),
                    Token
                )
                .ShouldSucceed()
        )
            .OrderBy(row => row.Name.Value)
            .ShouldBe([
                new CustomCommandSql.OverallRow(Name("a"), 2),
                new CustomCommandSql.OverallRow(Name("b"), 1),
            ]);
    }

    [Fact]
    public async Task FoldUses_KeepsTheTotalAndTheLastUse_AndLeavesNewerRows()
    {
        var cutoff = _at.AddDays(-366);
        await this.Use("hello", _user, cutoff.AddDays(-3));
        await this.Use("hello", _user, cutoff.AddDays(-2));
        await this.Use("hello", _user, cutoff.AddDays(-1));
        await this.Use("hello", _user, _at);
        await this.Use("hello", _other, cutoff.AddDays(-1));

        var candidates = await this
            ._env.Run(
                Db<DatabaseRuntime>.Query<CustomCommandSql.Candidate>(
                    CustomCommandSql.CompactionCandidates(cutoff, None, 200)
                ),
                Token
            )
            .ShouldSucceed();
        var keys = candidates.Map(candidate => candidate.Key);
        keys.ShouldBe([new UsageKey(_guild, Name("hello"), _user)]);

        var folded = await this
            ._env.Run(
                Db<DatabaseRuntime>.WriteReturning<CompactionSql.Folded>(
                    CustomCommandSql.FoldUses(keys, cutoff)
                ),
                Token
            )
            .ShouldSucceed();

        folded.ShouldBe(new CompactionSql.Folded(1, 3));
        (
            await this
                ._env.Run(
                    Db<DatabaseRuntime>.Query<CustomCommandSql.KeyTotal>(
                        CustomCommandSql.UseTotals(keys)
                    ),
                    Token
                )
                .ShouldSucceed()
        )
            .ShouldHaveSingleItem()
            .Total.ShouldBe(4);
        (await this.Stats("hello")).Total.ShouldBe(5);
        (
            await this
                ._env.Run(
                    Db<DatabaseRuntime>.Query<CustomCommandSql.Candidate>(
                        CustomCommandSql.CompactionCandidates(cutoff, None, 200)
                    ),
                    Token
                )
                .ShouldSucceed()
        ).ShouldBeEmpty();
    }

    private async Task<Seq<VersionEntry>> Page(
        Option<int> upTo,
        int count,
        string name = "hello"
    ) =>
        (
            await this
                ._env.Run(
                    Db<DatabaseRuntime>.Query<CustomCommandSql.VersionRow>(
                        CustomCommandSql.VersionPage(_guild, Name(name), upTo, count)
                    ),
                    Token
                )
                .ShouldSucceed()
        ).Map(row => row.ToEntry());

    private async Task<Option<LearnedCommand>> Version(DateTimeOffset at, string name = "hello") =>
        (
            await this
                ._env.Run(
                    Db<DatabaseRuntime>.QueryOptional<CustomCommandSql.CommandRow>(
                        CustomCommandSql.Version(_guild, Name(name), at)
                    ),
                    Token
                )
                .ShouldSucceed()
        ).Map(row => row.ToCommand());

    [Fact]
    public async Task Version_IsThatVersionWhole_WithItsRoles()
    {
        await this.Save(Command("hello", "old", _at.AddDays(-1), new CommandAccess([_role], [])));
        await this.Save(Command("hello", "new", _at));

        var old = (await this.Version(_at.AddDays(-1))).ShouldBeSome();

        old.Content.Value.ShouldBe("old");
        old.Access.ShouldBe(new CommandAccess([_role], []));
        (await this.Version(_at.AddDays(-2))).IsNone.ShouldBeTrue();
        (await this.Version(_at, "bye")).IsNone.ShouldBeTrue();
        await this.Save(Command("hello", "elsewhere", _at.AddDays(-3)), guild: _otherGuild);
        (await this.Version(_at.AddDays(-3))).IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task VersionPage_NumbersFromTheOldest_NewestFirst_UpToAndCounted()
    {
        for (var day = 1; day <= 5; day++)
            await this.Save(Command("hello", $"v{day}", _at.AddDays(day)));
        await this.Save(Command("bye", "other", _at));
        await this.Save(Command("hello", "elsewhere", _at), guild: _otherGuild);

        var newest = await this.Page(None, 2);
        newest.Map(entry => entry.Number).ShouldBe([5, 4]);
        newest.Head.ShouldBeSome().CreatedAt.ShouldBe(_at.AddDays(5));

        (await this.Page(Some(3), 2)).Map(entry => entry.Number).ShouldBe([3, 2]);
        (await this.Page(Some(1), 23)).Map(entry => entry.Number).ShouldBe([1]);

        var rows = await this
            ._env.Run(
                Db<DatabaseRuntime>.Query<CustomCommandSql.VersionRow>(
                    CustomCommandSql.VersionPage(_guild, Name("hello"), Some(3), 2)
                ),
                Token
            )
            .ShouldSucceed();
        rows.Map(row => row.Total).Distinct().ShouldBe([5]);
    }

    [Fact]
    public async Task VersionPage_NamesTheAuthor_AndNoOneForALegacyVersion()
    {
        await this.Save(
            Command("hello", "legacy", _at.AddDays(-1)) with
            {
                Author = new ModerationActor.System(),
            }
        );
        await this.Save(Command("hello", "named", _at));
        await this
            ._env.Run(
                Db<DatabaseRuntime>.Execute(
                    Sql.Write(
                        "Test.Seed",
                        """INSERT INTO "UsernameHistory" ("UserId", "Username", "Timestamp") VALUES (7, 'mara', @At)""",
                        new { At = _at }
                    )
                ),
                Token
            )
            .ShouldSucceed();

        var entries = await this.Page(None, 23);

        entries.Map(entry => entry.By).ShouldBe([Some("mara"), None]);
    }

    [Fact]
    public async Task VersionPage_OfAnUnknownName_IsEmpty() =>
        (await this.Page(None, 23, "nobody")).IsEmpty.ShouldBeTrue();

    [Fact]
    public async Task Unnamed_IncludesCommandUsersWithNoUsername()
    {
        await this.Use("hello", _user, _at);
        await this.Use("hello", _other, _at);
        await this
            ._env.Run(
                Db<DatabaseRuntime>.Execute(
                    Sql.Write(
                        "Test.Seed",
                        """INSERT INTO "UsernameHistory" ("UserId", "Username", "Timestamp") VALUES (@User, 'named', @At)""",
                        new { User = (long)_other.Value, At = _at }
                    )
                ),
                Token
            )
            .ShouldSucceed();

        (
            await this
                ._env.Run(
                    Db<DatabaseRuntime>.Query<UserId>(UserLogSql.Unnamed(new UserId(0), 10)),
                    Token
                )
                .ShouldSucceed()
        ).ShouldBe([_user]);
    }
}
