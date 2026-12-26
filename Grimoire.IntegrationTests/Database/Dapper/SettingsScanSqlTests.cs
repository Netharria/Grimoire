// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.SettingsCleanup;
using Grimoire.Functional.Effects;
using LanguageExt;
using static LanguageExt.Prelude;

namespace Grimoire.IntegrationTests.Database.Dapper;

/// <summary>The settings scan's statements, as production builds them, against Postgres.</summary>
[Collection(TestCollections.Database)]
public sealed class SettingsScanSqlTests(GrimoireCoreFactory factory) : IAsyncLifetime
{
    private static readonly GuildId _first = new(1UL);
    private static readonly GuildId _second = new(2UL);
    private static readonly GuildId _third = new(3UL);
    private static readonly DateTimeOffset _at = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);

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

    private Task<Fin<int>> Record(GuildId guild, DateTimeOffset at) =>
        this._env.Run(Db<DatabaseRuntime>.Execute(SettingsScanSql.Record(guild, at)), Token);

    private async Task<Seq<GuildId>> Due(Seq<GuildId> joined, int limit = 25) =>
        (
            await this._env.Run(
                Db<DatabaseRuntime>.Query<SettingsScanSql.DueGuild>(
                    SettingsScanSql.Due(joined, _at.AddDays(-7), limit)
                ),
                Token
            )
        )
            .ShouldSucceed()
            .Map(row => row.GuildId);

    [Fact]
    public async Task Due_NeverScannedFirst_ThenTheLongestAgo_AndNotTheRecentOnes()
    {
        await this.Record(_first, _at.AddDays(-8)).ShouldSucceed();
        await this.Record(_second, _at.AddDays(-1)).ShouldSucceed();

        (await this.Due(Seq(_first, _second, _third))).ShouldBe(Seq(_third, _first));
    }

    [Fact]
    public async Task Due_OnlyJoinedGuilds_UpToTheLimit()
    {
        await this.Record(new GuildId(9UL), _at.AddDays(-30)).ShouldSucceed();

        (await this.Due(Seq(_first, _second, _third), 2)).ShouldBe(Seq(_first, _second));
    }

    [Fact]
    public async Task Record_ASecondScanReplacesTheFirst()
    {
        await this.Record(_first, _at.AddDays(-8)).ShouldSucceed();
        await this.Record(_first, _at).ShouldSucceed();

        (await this.Due(Seq(_first))).ShouldBeEmpty();
    }
}
