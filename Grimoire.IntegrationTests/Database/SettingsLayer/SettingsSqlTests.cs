// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Data;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Settings;
using Grimoire.IntegrationTests.Database.Dapper;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;
using static LanguageExt.Prelude;

namespace Grimoire.IntegrationTests.Database.SettingsLayer;

/// <summary>
///     The settings statements, as production builds them, against Postgres. Reads run on a
///     read-only connection, so a statement marked as a read that writes fails here.
/// </summary>
[Collection("Settings collection")]
public sealed class SettingsSqlTests(SettingsTestsFactory factory) : IAsyncLifetime
{
    private static readonly GuildId _guild = new(1UL);
    private static readonly GuildId _otherGuild = new(2UL);
    private static readonly ModeratorId _moderator = new(999UL);
    private static readonly DateTimeOffset _at = new(2026, 11, 19, 9, 0, 0, TimeSpan.Zero);

    private DatabaseTestEnv _env = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        this._env = new DatabaseTestEnv(factory.ConnectionString);
        SettingsSql.RegisterDocuments();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await this._env.DisposeAsync();
        await factory.ResetDatabase();
    }

    private Task<Fin<int>> Insert(GuildId guild, int expected, ModuleStates document) =>
        this._env.Run(
            Db<DatabaseRuntime>.Execute(
                SettingsSql.InsertNextVersion(
                    guild,
                    SettingsDocument.Modules,
                    expected,
                    document,
                    _moderator,
                    _at
                )
            ),
            Token
        );

    private Task<Fin<Option<SettingsSql.DocumentRow<ModuleStates>>>> Latest(GuildId guild) =>
        this._env.Run(
            Db<DatabaseRuntime>.QueryOptional<SettingsSql.DocumentRow<ModuleStates>>(
                SettingsSql.LatestDocument(guild, SettingsDocument.Modules)
            ),
            Token
        );

    private Task<Fin<Seq<SettingsSql.HistoryRow<ModuleStates>>>> History(int limit) =>
        this._env.Run(
            Db<DatabaseRuntime>.Query<SettingsSql.HistoryRow<ModuleStates>>(
                SettingsSql.History(_guild, SettingsDocument.Modules, limit)
            ),
            Token
        );

    private Task<Fin<int>> Raw(string sql) =>
        this._env.Run(Db<DatabaseRuntime>.Execute(Sql.Write("Test.Seed", sql)), Token);

    [Fact]
    public async Task Latest_OfNothing_IsNoRow() =>
        (await this.Latest(_guild)).ShouldSucceed().IsNone.ShouldBeTrue();

    [Fact]
    public async Task Latest_IsTheNewestVersion_OfThatGuildAndKindOnly()
    {
        await this.Insert(_guild, 0, new ModuleStates { Leveling = true });
        await this.Insert(_guild, 1, new ModuleStates { Leveling = true, UserLog = true });
        await this.Insert(_guild, 2, new ModuleStates { Moderation = true });
        await this.Insert(_otherGuild, 0, new ModuleStates { AntiSpam = true });
        await this.Raw(
            """
            INSERT INTO "Settings"."GuildSettings" ("GuildId", "Document", "Version", "Value", "SetBy", "SetAt")
            VALUES (1, 'General', 9, '{}', 0, now())
            """
        );

        var latest = (await this.Latest(_guild)).ShouldSucceed().ShouldBeSome();

        latest.Version.ShouldBe(3);
        latest.Value.Value.ShouldBe(new ModuleStates { Moderation = true });
    }

    [Fact]
    public async Task Latest_ReadsASnowflakeWrittenAsAJsonNumber()
    {
        await this.Raw(
            """
            INSERT INTO "Settings"."GuildSettings" ("GuildId", "Document", "Version", "Value", "SetBy", "SetAt")
            VALUES (1, 'General', 1, '{"UserCommandChannel": 1290123456789012345}', 0, now())
            """
        );

        var row = (
            await this._env.Run(
                Db<DatabaseRuntime>.QueryOptional<SettingsSql.DocumentRow<GeneralConfig>>(
                    SettingsSql.LatestDocument(_guild, SettingsDocument.General)
                ),
                Token
            )
        )
            .ShouldSucceed()
            .ShouldBeSome();

        row.Value.Value.UserCommandChannel.ShouldBe(new ChannelId(1_290_123_456_789_012_345));
    }

    [Fact]
    public async Task Latest_OfADocumentThatDoesNotParse_IsADefect_NotAnOutage()
    {
        await this.Raw(
            """
            INSERT INTO "Settings"."GuildSettings" ("GuildId", "Document", "Version", "Value", "SetBy", "SetAt")
            VALUES (1, 'Modules', 1, '{"Leveling": "not a flag"}', 0, now())
            """
        );

        var error = (await this.Latest(_guild)).ShouldFail();

        error.ShouldNotBeOfType<Unavailable>();
        Outcome.Classify(error, false).ShouldBe(CommandOutcome.Defect);
        error.Message.ShouldContain(SettingsSql.LatestDocumentName);
    }

    [Fact]
    public async Task Insert_AtTheExpectedVersion_StoresOneRow_WithWhoAndWhen()
    {
        (await this.Insert(_guild, 0, new ModuleStates { Leveling = true }))
            .ShouldSucceed()
            .ShouldBe(1);

        var history = (await this.History(11)).ShouldSucceed().ShouldHaveSingleItem();
        history.Version.ShouldBe(1);
        history.ToVersion().Provenance.ShouldBe(new Provenance.SetBy(_moderator, _at));
    }

    [Fact]
    public async Task Insert_AtAStaleVersion_StoresNothing()
    {
        await this.Insert(_guild, 0, new ModuleStates { Leveling = true });

        (await this.Insert(_guild, 0, new ModuleStates { UserLog = true }))
            .ShouldSucceed()
            .ShouldBe(0);

        (await this.Latest(_guild))
            .ShouldSucceed()
            .ShouldBeSome()
            .Value.Value.ShouldBe(new ModuleStates { Leveling = true });
    }

    [Fact]
    public async Task TwoInserts_AtTheSameVersion_StoreOne()
    {
        var results = await Task.WhenAll(
            this.Insert(_guild, 0, new ModuleStates { Leveling = true }),
            this.Insert(_guild, 0, new ModuleStates { UserLog = true })
        );

        results.Select(result => result.ShouldSucceed()).Sum().ShouldBe(1);
        (await this.History(11)).ShouldSucceed().Count.ShouldBe(1);
    }

    [Fact]
    public async Task History_OfNothing_IsEmpty_WithATotalOfNothing() =>
        SettingsSql
            .ToHistory((await this.History(11)).ShouldSucceed())
            .ShouldBe(new SettingsHistory<ModuleStates>([], 0));

    [Fact]
    public async Task History_IsTheNewestFirst_WithTheTotalBeforeTheLimit()
    {
        for (var version = 0; version < 14; version++)
            await this.Insert(_guild, version, new ModuleStates { Leveling = version % 2 == 0 });

        var history = SettingsSql.ToHistory((await this.History(11)).ShouldSucceed());

        history.Total.ShouldBe(14);
        history
            .Newest.Map(version => version.Version)
            .ShouldBe(toSeq(Enumerable.Range(4, 11).Reverse()));
    }

    [Fact]
    public async Task History_ReadsTheLegacyCopysSentinels_AsCopied()
    {
        await this.Raw(
            """
            INSERT INTO "Settings"."GuildSettings" ("GuildId", "Document", "Version", "Value", "SetBy", "SetAt")
            VALUES (1, 'Modules', 1, '{"Leveling": true}', 0, '0001-01-01T00:00:00Z')
            """
        );

        SettingsSql
            .ToHistory((await this.History(11)).ShouldSucceed())
            .Newest.ShouldHaveSingleItem()
            .Provenance.ShouldBe(new Provenance.Copied());
    }
}
