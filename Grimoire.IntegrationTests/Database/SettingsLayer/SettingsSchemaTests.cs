// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;
using Npgsql;

namespace Grimoire.IntegrationTests.Database.SettingsLayer;

/// <summary>
///     The document write race, the state tables' check constraints and in-force indexes, and a state change from a
///     state it may not leave.
/// </summary>
[Collection("Settings collection")]
public sealed class SettingsSchemaTests(SettingsTestsFactory factory) : IAsyncLifetime
{
    private const string CheckViolation = "23514";
    private const string UniqueViolation = "23505";
    private static readonly GuildId _guildId = new(1UL);
    private static readonly ModeratorId _modId = new(999UL);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;
    public async ValueTask DisposeAsync() => await factory.ResetDatabase();

    /// <summary>
    ///     Writers that start from the same version all land: each loser re-reads and re-applies, so no change is lost.
    ///     Three writers is the most the three tries are sure to cover.
    /// </summary>
    [Fact]
    public async Task ConcurrentWritesToOneDocument_AllLand()
    {
        var writes = new Func<LevelingConfig, LevelingConfig>[]
        {
            config => config with { XpGainAmount = XpGainAmount.FromDatabase(10) },
            config => config with { LevelScalingBase = LevelScalingBase.FromDatabase(20) },
            config => config with { LevelScalingModifier = LevelScalingModifier.FromDatabase(30) }
        };

        var results = await Task.WhenAll(writes.Select(write =>
            LiveSettingsFactory.Create(factory.ConnectionString).Update(_guildId, _modId, write)));

        results.ShouldAllBe(result => result.IsSucc);
        var config = await LiveSettingsFactory.Create(factory.ConnectionString).ReadAsync<LevelingConfig>(_guildId);
        config.XpGainAmount!.Value.Value.ShouldBe(10);
        config.LevelScalingBase!.Value.Value.ShouldBe(20);
        config.LevelScalingModifier!.Value.Value.ShouldBe(30);
        (await factory.Rows.Query<SettingsRows.StoredDocument>(
                SettingsRows.Versions(_guildId, SettingsDocument.Leveling)))
            .Select(row => row.Version).ShouldBe([1, 2, 3]);
    }

    [Fact]
    public async Task EachWrite_IsANewVersion_WithWhoAndWhen()
    {
        var settings = LiveSettingsFactory.Create(factory.ConnectionString);
        (await settings.Update<ModuleStates>(_guildId, _modId,
            modules => modules.With(ToggleableModule.Leveling, true))).ShouldBeSaved();
        (await settings.Update<ModuleStates>(_guildId, new ModeratorId(5),
            modules => modules.With(ToggleableModule.Leveling, false))).ShouldBeSaved();

        var rows = await factory.Rows.Query<SettingsRows.StoredDocument>(
            SettingsRows.Versions(_guildId, SettingsDocument.Modules));
        rows.Select(row => (row.Version, row.SetBy)).ShouldBe([(1, _modId), (2, new ModeratorId(5))]);
        rows[0].Parse<ModuleStates>().Leveling.ShouldBeTrue();
        rows[1].Value.ShouldBe("{}");
    }

    [Fact]
    public async Task AModuleToggle_LeavesTheModulesSettingsAlone()
    {
        var settings = LiveSettingsFactory.Create(factory.ConnectionString);
        (await settings.Update<LevelingConfig>(_guildId, _modId,
            config => config with { XpGainAmount = XpGainAmount.FromDatabase(10) })).ShouldBeSaved();
        foreach (var enabled in new[] { true, false, true })
            (await settings.Update<ModuleStates>(_guildId, _modId,
                modules => modules.With(ToggleableModule.Leveling, enabled))).ShouldBeSaved();

        (await settings.ReadAsync<LevelingConfig>(_guildId)).XpGainAmount!.Value.Value.ShouldBe(10);
        (await factory.Rows.Single<long>(SettingsRows.VersionCount(_guildId, SettingsDocument.Leveling)))
            .ShouldBe(1);
    }

    [Theory]
    [InlineData("""{"Leveling":true}""", 0)]
    [InlineData("[]", 1)]
    [InlineData("1", 1)]
    public async Task ADocumentRow_NeedsAVersionFromOne_AndAnObject(string value, int version)
        => (await Should.ThrowAsync<PostgresException>(() => ExecuteAsync($"""
                                                                           INSERT INTO "Settings"."GuildSettings" ("GuildId", "Document", "Version", "Value", "SetBy", "SetAt")
                                                                           VALUES (1, 'Modules', {version}, '{value}', 0, now());
                                                                           """))).SqlState.ShouldBe(CheckViolation);

    /// <summary>
    ///     A mute row is refused unless it holds what its state needs: Active its start, Expired its end, Removed its
    ///     moderator; a Pending row has no start, only a Removed row has a moderator, and any other state is refused.
    /// </summary>
    [Theory]
    [InlineData("'Active', NULL, NULL, NULL")]
    [InlineData("'Pending', now(), NULL, NULL")]
    [InlineData("'Expired', now(), NULL, NULL")]
    [InlineData("'Expired', now(), now(), 5")]
    [InlineData("'Removed', now(), now(), NULL")]
    [InlineData("'Lifted', now(), NULL, NULL")]
    public async Task AMuteRow_HoldsExactlyWhatItsStateNeeds(string state)
        => (await Should.ThrowAsync<PostgresException>(() => ExecuteAsync($"""
                                                                           INSERT INTO "Settings"."Mutes" ("GuildId", "UserId", "SinId", "ModeratorId", "SetAt", "EndTime",
                                                                               "State", "ActivatedAt", "EndedAt", "RemovedBy")
                                                                           VALUES (1, 2, 3, 9, now(), now() + interval '1 hour', {state});
                                                                           """))).SqlState.ShouldBe(CheckViolation);

    [Fact]
    public async Task AMember_HasAtMostOneMuteInForce_ButAnyNumberEnded()
    {
        await ExecuteAsync("""
                           INSERT INTO "Settings"."Mutes" ("GuildId", "UserId", "SinId", "ModeratorId", "SetAt", "EndTime", "State",
                               "ActivatedAt", "EndedAt", "RemovedBy")
                           VALUES (1, 2, 3, 9, now(), now(), 'Removed', now(), now(), 9),
                                  (1, 2, 4, 9, now(), now(), 'Expired', now(), now(), NULL),
                                  (1, 2, 5, 9, now(), now() + interval '1 hour', 'Active', now(), NULL, NULL);
                           """);

        (await Should.ThrowAsync<PostgresException>(() => ExecuteAsync("""
                                                                       INSERT INTO "Settings"."Mutes" ("GuildId", "UserId", "SinId", "ModeratorId", "SetAt", "EndTime", "State")
                                                                       VALUES (1, 2, 6, 9, now(), now() + interval '1 hour', 'Pending');
                                                                       """))).SqlState.ShouldBe(UniqueViolation);
    }

    [Theory]
    [InlineData("ChannelLocks", ", \"PreviouslyAllowed\", \"PreviouslyDenied\"", ", 0, 0")]
    [InlineData("ThreadLocks", "", "")]
    public async Task AChannel_HasAtMostOneLockInForce(string table, string columns, string values)
    {
        var insert = $"""
                      INSERT INTO "Settings"."{table}" ("GuildId", "ChannelId", "ModeratorId", "SetAt", "EndTime", "State",
                          "ActivatedAt"{columns})
                      VALUES (1, 2, 9, now(), now() + interval '1 hour', 'Active', now(){values});
                      """;
        await ExecuteAsync(insert);

        (await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(insert))).SqlState.ShouldBe(UniqueViolation);
    }

    [Fact]
    public async Task EachMute_ComesFromItsOwnSin()
    {
        await ExecuteAsync("""
                           INSERT INTO "Settings"."Mutes" ("GuildId", "UserId", "SinId", "ModeratorId", "SetAt", "EndTime", "State",
                                                           "ActivatedAt")
                           VALUES (1, 2, 7, 9, now(), now() + interval '1 hour', 'Active', now());
                           """);

        (await Should.ThrowAsync<PostgresException>(() => ExecuteAsync("""
                                                                       INSERT INTO "Settings"."Mutes" ("GuildId", "UserId", "SinId", "ModeratorId", "SetAt", "EndTime", "State")
                                                                       VALUES (1, 3, 7, 9, now(), now() + interval '1 hour', 'Pending');
                                                                       """))).SqlState.ShouldBe(UniqueViolation);
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(factory.ConnectionString);
        await connection.OpenAsync(Token);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Token);
    }
}
