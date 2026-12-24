// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.UserLogging;
using Grimoire.Functional.Data;
using Grimoire.Functional.Effects;
using LanguageExt;
using static LanguageExt.Prelude;

namespace Grimoire.IntegrationTests.Database.Dapper;

[Collection(TestCollections.Database)]
public sealed class UserLogSqlTests(GrimoireCoreFactory factory) : IAsyncLifetime
{
    private static readonly GuildId _guild = new(1UL);
    private static readonly GuildId _other = new(2UL);
    private static readonly UserId _user = new(40UL);
    private static readonly DateTimeOffset _at = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);

    private static readonly Seq<ProfileField> _all =
    [
        ProfileField.Username,
        ProfileField.DisplayName,
        ProfileField.Avatar,
    ];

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
        await this.Raw("REFRESH MATERIALIZED VIEW leaderboard_view");
        await this._env.DisposeAsync();
    }

    private static MemberProfile Profile(
        string username = "user1",
        string displayName = "user1",
        string avatar = "https://cdn.discordapp.com/avatars/40/abc.png?size=1024",
        GuildId? guild = null,
        UserId? user = null
    ) =>
        new(
            guild ?? _guild,
            user ?? _user,
            Username.FromDiscord(username),
            DisplayName.FromDiscord(displayName),
            false,
            AvatarUrl.FromDiscord(avatar),
            avatar
        );

    private Task<StoredProfile> Latest(GuildId? guild = null) =>
        this
            ._env.Run(
                Db<DatabaseRuntime>.QuerySingle<UserLogSql.LatestRow>(
                    UserLogSql.Latest(guild ?? _guild, _user)
                ),
                Token
            )
            .ShouldSucceed()
            .Map(row => row.ToStored());

    private Task<Unit> Record(MemberProfile profile, Seq<ProfileField> fields, DateTimeOffset at) =>
        this
            ._env.Run(
                Db<DatabaseRuntime>.Transaction(session =>
                    from _ in session.Execute(UserLogSql.Lock(profile.User))
                    from __ in session.Execute(UserLogSql.Record(profile, fields, at))
                    select unit
                ),
                Token
            )
            .ShouldSucceed();

    private Task<UserLogSql.RecordedCounts> RecordMany(
        GuildId guild,
        params MemberProfile[] profiles
    ) =>
        this
            ._env.Run(
                Db<DatabaseRuntime>.WriteReturning<UserLogSql.RecordedCounts>(
                    UserLogSql.RecordMany(
                        guild,
                        toSeq(profiles.Select(profile => (profile, _all))),
                        _at
                    )
                ),
                Token
            )
            .ShouldSucceed();

    private Task<int> Raw(string sql, object? parameters = null) =>
        this
            ._env.Run(Db<DatabaseRuntime>.Execute(Sql.Write("Test.Raw", sql, parameters)), Token)
            .ShouldSucceed();

    private Task<long> Count(string table) =>
        this
            ._env.Run(
                Db<DatabaseRuntime>.QuerySingle<long>(
                    Sql.Read("Test.Count", $"""SELECT count(*) FROM "{table}" """)
                ),
                Token
            )
            .ShouldSucceed();

    [Fact]
    public async Task Latest_WithNoRows_IsAllMissing()
    {
        var stored = await this.Latest();

        stored.Username.ShouldBe(None);
        stored.DisplayName.ShouldBeOfType<StoredDisplayName.Missing>();
        stored.Avatar.ShouldBe(None);
    }

    [Fact]
    public async Task Latest_TellsALegacyNullRowFromNoRow()
    {
        await this.Raw(
            """
            INSERT INTO "ServerDisplayNameHistory" ("UserId", "GuildId", "DisplayName", "Timestamp")
            VALUES (40, 1, NULL, @At)
            """,
            new { At = _at }
        );

        (await this.Latest()).DisplayName.ShouldBeOfType<StoredDisplayName.LegacyNoNickname>();
        (await this.Latest(_other)).DisplayName.ShouldBeOfType<StoredDisplayName.Missing>();
    }

    [Fact]
    public async Task Latest_ReadsTheNewestOfEach()
    {
        await this.Record(
            Profile("first", "First", "https://cdn.discordapp.com/avatars/40/a.png"),
            _all,
            _at
        );
        await this.Record(
            Profile("second", "Second", "https://cdn.discordapp.com/avatars/40/b.png"),
            _all,
            _at.AddMinutes(1)
        );

        (await this.Latest()).ShouldBe(
            StoredProfile.Of(
                Profile("second", "Second", "https://cdn.discordapp.com/avatars/40/b.png")
            )
        );
    }

    [Fact]
    public async Task Record_WritesOnlyTheFieldsAsked()
    {
        await this.Record(Profile(), [ProfileField.DisplayName], _at);

        (await this.Count("UsernameHistory")).ShouldBe(0);
        (await this.Count("ServerDisplayNameHistory")).ShouldBe(1);
        (await this.Count("Avatars")).ShouldBe(0);
    }

    [Fact]
    public async Task Record_Repeated_WritesNothing()
    {
        await this.Record(Profile(), _all, _at);
        await this.Record(Profile(), _all, _at.AddMinutes(1));

        (await this.Count("UsernameHistory")).ShouldBe(1);
        (await this.Count("ServerDisplayNameHistory")).ShouldBe(1);
        (await this.Count("Avatars")).ShouldBe(1);
    }

    [Fact]
    public async Task Record_FromASecondGuild_WritesNoSecondUsername()
    {
        await this.Record(Profile(), _all, _at);
        await this.Record(Profile(guild: _other), _all, _at.AddSeconds(30));

        (await this.Count("UsernameHistory")).ShouldBe(1);
        (await this.Count("ServerDisplayNameHistory")).ShouldBe(2);
    }

    [Fact]
    public async Task Record_AnOlderEqualValue_DoesNotSkipANewChange()
    {
        await this.Record(Profile("a"), [ProfileField.Username], _at);
        await this.Record(Profile("b"), [ProfileField.Username], _at.AddMinutes(1));
        await this.Record(Profile("a"), [ProfileField.Username], _at.AddMinutes(2));

        (await this.Count("UsernameHistory")).ShouldBe(3);
    }

    [Fact]
    public async Task Record_RacingForTheSameChange_WritesOneRow()
    {
        await Task.WhenAll(
            Enumerable
                .Range(0, 8)
                .Select(i =>
                    this.Record(Profile("new"), [ProfileField.Username], _at.AddTicks(i * 10))
                )
        );

        (await this.Count("UsernameHistory")).ShouldBe(1);
    }

    [Fact]
    public async Task RecordMany_AMemberOfTwoGuilds_GetsOneUsernameRow()
    {
        var first = await this.RecordMany(_guild, Profile());
        var second = await this.RecordMany(_other, Profile(guild: _other));

        first.ShouldBe(new UserLogSql.RecordedCounts(1, 1, 1));
        second.ShouldBe(new UserLogSql.RecordedCounts(0, 1, 1));
    }

    [Fact]
    public async Task RecordMany_Rerun_WritesNothing()
    {
        await this.RecordMany(_guild, Profile(), Profile(user: new UserId(41)));

        (await this.RecordMany(_guild, Profile(), Profile(user: new UserId(41)))).ShouldBe(
            new UserLogSql.RecordedCounts(0, 0, 0)
        );
    }

    [Fact]
    public async Task LatestOf_ReturnsARowForEveryUser()
    {
        await this.RecordMany(_guild, Profile());
        var users = toSeq(Enumerable.Range(40, 1000).Select(id => new UserId((ulong)id)).ToArray());

        var rows = await this
            ._env.Run(
                Db<DatabaseRuntime>.Fold<UserLogSql.LatestOfRow, Seq<UserLogSql.LatestOfRow>>(
                    UserLogSql.LatestOf(_guild, users),
                    [],
                    (found, row) => found.Add(row)
                ),
                Token
            )
            .ShouldSucceed();

        rows.Count.ShouldBe(1000);
        rows.Find(row => row.Id == _user)
            .Map(row => row.ToStored())
            .ShouldBe(Some(StoredProfile.Of(Profile())));
        rows.Find(row => row.Id == new UserId(41))
            .Map(row => row.ToStored().Username)
            .ShouldBe(Some(Option<Username>.None));
    }

    private Task<int> RecordUsername(string name, DateTimeOffset at) =>
        this
            ._env.Run(
                Db<DatabaseRuntime>.Transaction(session =>
                    from _ in session.Execute(UserLogSql.Lock(_user))
                    from rows in session.Execute(
                        UserLogSql.RecordUsername(_user, Username.FromDiscord(name), at)
                    )
                    select rows
                ),
                Token
            )
            .ShouldSucceed();

    private Task<Seq<UserId>> Unnamed(ulong after = 0, int batch = 100) =>
        this
            ._env.Run(
                Db<DatabaseRuntime>.Query<UserId>(UserLogSql.Unnamed(new UserId(after), batch)),
                Token
            )
            .ShouldSucceed();

    private async Task Ranked(params ulong[] users)
    {
        foreach (var user in users)
            await this.Raw(
                """
                INSERT INTO "XpHistory" ("GuildId", "UserId", "At", "Type", "Xp") VALUES (@Guild, @User, @At, 'Earned', 10)
                """,
                new
                {
                    Guild = (long)_guild.Value,
                    User = (long)user,
                    At = _at,
                }
            );
        await this.Raw("REFRESH MATERIALIZED VIEW leaderboard_view");
    }

    [Fact]
    public async Task RecordUsername_WritesTheFirstRow_ThenNothingForTheSameName_AndARowForANewOne()
    {
        (await this.RecordUsername("alice", _at)).ShouldBe(1);
        (await this.RecordUsername("alice", _at.AddMinutes(1))).ShouldBe(0);
        (await this.RecordUsername("alicia", _at.AddMinutes(2))).ShouldBe(1);

        (await this.Count("UsernameHistory")).ShouldBe(2);
    }

    [Fact]
    public async Task Unnamed_ReturnsRankedUsersWithNoUsername_AfterTheCursor_InIdOrder()
    {
        await this.Ranked(43, 41, 42, 40);
        await this.RecordUsername("named", _at);

        (await this.Unnamed()).ShouldBe([new UserId(41), new UserId(42), new UserId(43)]);
        (await this.Unnamed(41)).ShouldBe([new UserId(42), new UserId(43)]);
        (await this.Unnamed(batch: 1)).ShouldBe([new UserId(41)]);
    }

    [Fact]
    public async Task Unnamed_LeavesOutUsersWhoAreNotRanked() =>
        (await this.Unnamed()).ShouldBeEmpty();
}
