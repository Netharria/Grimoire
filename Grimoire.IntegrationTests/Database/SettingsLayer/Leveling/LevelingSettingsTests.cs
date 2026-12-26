// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;

namespace Grimoire.IntegrationTests.Database.SettingsLayer.Leveling;

/// <summary>The leveling document through the live settings capability.</summary>
[Collection("Settings collection")]
public sealed class LevelingSettingsTests(SettingsTestsFactory factory) : IAsyncLifetime
{
    private static readonly GuildId _guildId = new(1UL);
    private static readonly ModeratorId _modId = new(999UL);

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync() => await factory.ResetDatabase();

    /// <summary>A failed lookup is reported as a failure and isn't cached.</summary>
    [Fact]
    public async Task ALookupDuringAnOutage_Fails_AndIsNotCached()
    {
        (
            await LiveSettingsFactory
                .Create(factory.ConnectionString)
                .Update<LevelingConfig>(_guildId, _modId, config =>
                    config with
                    {
                        XpGainAmount = XpGainAmount.FromDatabase(42),
                    }
                )
        ).ShouldBeSaved();
        var down = true;
        var settings = LiveSettingsFactory.Create(factory.ConnectionString, () => down);

        (await SettingsDocuments.Run(settings.Read<LevelingConfig>(_guildId)))
            .ShouldFail()
            .ShouldBeOfType<Unavailable>();

        down = false;
        (await settings.ReadAsync<LevelingConfig>(_guildId)).XpGainAmount!.Value.Value.ShouldBe(42);
    }

    /// <summary>
    ///     A stored value outside today's limits, such as a Base of 1000 copied in by the migration, is kept on
    ///     read.
    /// </summary>
    [Fact]
    public async Task ALegacyValueOutsideTodaysLimits_IsKept()
    {
        await SettingsRows.AddNextVersion(
            factory.Rows,
            _guildId,
            new LevelingConfig
            {
                LevelScalingBase = LevelScalingBase.FromDatabase(1000),
                XpTimeout = XpTimeoutPeriod.FromDatabase(90_000),
            },
            _modId
        );

        var config = await LiveSettingsFactory
            .Create(factory.ConnectionString)
            .ReadAsync<LevelingConfig>(_guildId);

        config.LevelScalingBase!.Value.Value.ShouldBe(1000);
        config.XpTimeout!.Value.Value.ShouldBe(TimeSpan.FromHours(25));
    }

    [Fact]
    public async Task TwoGuilds_IndependentSettings_NoInterference()
    {
        var guildB = new GuildId(2UL);
        var settings = LiveSettingsFactory.Create(factory.ConnectionString);

        (
            await settings.Update<LevelingConfig>(_guildId, _modId, config =>
                config with
                {
                    LevelScalingBase = LevelScalingBase.FromDatabase(100),
                }
            )
        ).ShouldBeSaved();
        (
            await settings.Update<LevelingConfig>(guildB, _modId, config =>
                config with
                {
                    LevelScalingBase = LevelScalingBase.FromDatabase(200),
                }
            )
        ).ShouldBeSaved();

        var fresh = LiveSettingsFactory.Create(factory.ConnectionString);
        (await fresh.ReadAsync<LevelingConfig>(_guildId)).LevelScalingBase!.Value.Value.ShouldBe(
            100
        );
        (await fresh.ReadAsync<LevelingConfig>(guildB)).LevelScalingBase!.Value.Value.ShouldBe(200);
    }
}
