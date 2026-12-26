// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.UserLogging;
using Grimoire.Features.Shared.MemberNames;
using Grimoire.Functional.Effects;
using LanguageExt;
using static LanguageExt.Prelude;

namespace Grimoire.IntegrationTests.Database.Dapper;

/// <summary><c>MemberNameSql.Of</c>: each id asked for, with its newest names in the guild.</summary>
[Collection(TestCollections.Database)]
public sealed class MemberNameSqlTests(GrimoireCoreFactory factory) : IAsyncLifetime
{
    private static readonly GuildId _guild = new(1UL);
    private static readonly GuildId _other = new(2UL);
    private static readonly UserId _named = new(40UL);
    private static readonly UserId _elsewhere = new(41UL);
    private static readonly UserId _unknown = new(42UL);
    private static readonly DateTimeOffset _at = new(2026, 12, 26, 10, 0, 0, TimeSpan.Zero);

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
        await this._env.DisposeAsync();
    }

    private static MemberProfile Profile(
        GuildId guild,
        UserId user,
        string username,
        string display
    ) =>
        new(
            guild,
            user,
            Username.FromDiscord(username),
            DisplayName.FromDiscord(display),
            true,
            AvatarUrl.FromDiscord($"https://cdn.discordapp.com/avatars/{user.Value}/a.png"),
            $"https://cdn.discordapp.com/avatars/{user.Value}/a.png"
        );

    private Task<UserLogSql.RecordedCounts> Record(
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

    private Task<Seq<MemberNameSql.Named>> Names(params UserId[] users) =>
        this
            ._env.Run(
                Db<DatabaseRuntime>.Query<MemberNameSql.Named>(
                    MemberNameSql.Of(_guild, toSeq(users))
                ),
                Token
            )
            .ShouldSucceed();

    [Fact]
    public async Task Each_member_asked_for_is_read_with_their_names_in_the_guild()
    {
        await this.Record(_guild, Profile(_guild, _named, "mara_s", "Mara"));
        await this.Record(_other, Profile(_other, _elsewhere, "robin.k", "Robin"));

        var names = await this.Names(_named, _elsewhere, _unknown);

        names
            .OrderBy(row => row.User.Value)
            .ShouldBe([
                new MemberNameSql.Named(_named, "Mara", "mara_s"),
                new MemberNameSql.Named(_elsewhere, null, "robin.k"),
                new MemberNameSql.Named(_unknown, null, null),
            ]);
    }
}
