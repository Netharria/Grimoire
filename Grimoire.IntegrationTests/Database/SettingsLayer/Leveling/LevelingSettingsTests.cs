// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain.Values;

using Grimoire.Settings.Domain.Documents;

namespace Grimoire.IntegrationTests.Database.SettingsLayer.Leveling;

[Collection("Settings collection")]
public sealed class LevelingSettingsTests(SettingsTestsFactory factory) : IAsyncLifetime
{
    private static readonly GuildId _guildId = new(1UL);
    private static readonly ModeratorId _modId = new(999UL);
    private readonly SettingsModule _sut = SettingsModuleFactory.Create(factory.ConnectionString);

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;
    public async ValueTask DisposeAsync() => await factory.ResetDatabase();

    [Fact]
    public async Task NoRows_ReturnsAllDefaults()
    {
        var settings = await this._sut.GetLevelingSettings(_guildId, TestContext.Current.CancellationToken)
            .ShouldSucceed();

        settings.XpTimeoutPeriod.Value.ShouldBe(TimeSpan.FromMinutes(3));
        settings.Base.Value.ShouldBe(15);
        settings.Modifier.Value.ShouldBe(50);
        settings.Amount.Value.ShouldBe(5);
    }

    /// <summary>
    ///     S-2: a failed lookup is reported as a failure and isn't cached. Caching the defaults would give the guild
    ///     the wrong XP amount, timeout and level curve for a day.
    /// </summary>
    /// <remarks>Cases: XC-106.</remarks>
    [Fact]
    public async Task ALookupDuringAnOutage_Fails_AndIsNotCached()
    {
        (await this._sut.SetLevelingSettings(_guildId, _modId, LevelSettings.Amount, 42,
            TestContext.Current.CancellationToken)).ShouldBeSaved();
        var down = true;
        var sut = SettingsModuleFactory.Create(factory.ConnectionString, () => down);

        (await sut.GetLevelingSettings(_guildId, TestContext.Current.CancellationToken))
            .ShouldFail().ShouldBeOfType<Unavailable>();

        down = false;
        (await sut.GetLevelingSettings(_guildId, TestContext.Current.CancellationToken)).ShouldSucceed()
            .Amount.Value.ShouldBe(42);
    }

    /// <summary>The definition: count thresholds one at a time. Only for amounts small enough to count.</summary>
    private static int CountUp(int levelBase, int modifier, long xp)
    {
        for (var i = 0; ; i++)
            if (xp < levelBase + (long)Math.Round(levelBase * (modifier / 100.0) * i) * i)
                return i + 1;
    }

    /// <summary>
    ///     S-1: a value main allowed but today's limits don't, such as a Base of 1000 copied in by the migration,
    ///     is kept. Rejecting it on read made every lookup fail and stopped leveling for the whole guild.
    /// </summary>
    [Fact]
    public async Task ALegacyValueOutsideTodaysLimits_IsKept()
    {
        await using (var dbContext = factory.CreateDbContext())
        {
            dbContext.GuildSettings.Add(SettingsRows.Document(_guildId, new LevelingConfig
            {
                LevelScalingBase = Grimoire.Settings.Domain.Values.LevelScalingBase.FromDatabase(1000),
                XpTimeout = Grimoire.Settings.Domain.Values.XpTimeoutPeriod.FromDatabase(90_000)
            }, setBy: _modId));
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var settings = (await this._sut.GetLevelingSettings(_guildId, TestContext.Current.CancellationToken)).ShouldSucceed();

        settings.Base.Value.ShouldBe(1000);
        settings.XpTimeoutPeriod.Value.ShouldBe(TimeSpan.FromHours(25));
    }

    [Fact]
    public async Task SetTextTime_RoundTrips()
    {
        await this._sut.SetLevelingSettings(_guildId, _modId, LevelSettings.XpTimeoutPeriod, 10,
            TestContext.Current.CancellationToken);

        var settings = await this._sut.GetLevelingSettings(_guildId, TestContext.Current.CancellationToken)
            .ShouldSucceed();

        settings.XpTimeoutPeriod.Value.ShouldBe(TimeSpan.FromMinutes(10));
    }

    [Fact]
    public async Task SetBase_RoundTrips()
    {
        await this._sut.SetLevelingSettings(_guildId, _modId, LevelSettings.Base, 20,
            TestContext.Current.CancellationToken);

        var settings = await this._sut.GetLevelingSettings(_guildId, TestContext.Current.CancellationToken)
            .ShouldSucceed();

        settings.Base.Value.ShouldBe(20);
    }

    [Fact]
    public async Task SetModifier_RoundTrips()
    {
        await this._sut.SetLevelingSettings(_guildId, _modId, LevelSettings.Modifier, 100,
            TestContext.Current.CancellationToken);

        var settings = await this._sut.GetLevelingSettings(_guildId, TestContext.Current.CancellationToken)
            .ShouldSucceed();

        settings.Modifier.Value.ShouldBe(100);
    }

    [Fact]
    public async Task SetAmount_RoundTrips()
    {
        await this._sut.SetLevelingSettings(_guildId, _modId, LevelSettings.Amount, 10,
            TestContext.Current.CancellationToken);

        var settings = await this._sut.GetLevelingSettings(_guildId, TestContext.Current.CancellationToken)
            .ShouldSucceed();

        settings.Amount.Value.ShouldBe(10);
    }

    [Fact]
    public async Task MultipleWrites_LatestWins()
    {
        await this._sut.SetLevelingSettings(_guildId, _modId, LevelSettings.Base, 20,
            TestContext.Current.CancellationToken);
        await this._sut.SetLevelingSettings(_guildId, _modId, LevelSettings.Base, 30,
            TestContext.Current.CancellationToken);

        // Fresh SUT to bypass the cache populated by the second write.
        var freshSut = SettingsModuleFactory.Create(factory.ConnectionString);
        var settings = await freshSut.GetLevelingSettings(_guildId, TestContext.Current.CancellationToken)
            .ShouldSucceed();

        settings.Base.Value.ShouldBe(30);
    }

    [Fact]
    public async Task RedundantWrite_ReturnsUnchanged_NoNewRow()
    {
        await this._sut.SetLevelingSettings(_guildId, _modId, LevelSettings.Base, 20,
            TestContext.Current.CancellationToken);

        var result = await this._sut.SetLevelingSettings(_guildId, _modId, LevelSettings.Base, 20,
            TestContext.Current.CancellationToken);

        result.ShouldBeUnchanged();

        await using var db = factory.CreateDbContext();
        var count = await db.GuildSettings
            .Where(x => x.GuildId == _guildId && x.Document == SettingsDocument.Leveling)
            .CountAsync(TestContext.Current.CancellationToken);
        count.ShouldBe(1);
    }

    [Fact]
    public async Task NewValue_ReturnsWritten_CacheInvalidated()
    {
        await this._sut.SetLevelingSettings(_guildId, _modId, LevelSettings.Base, 20,
            TestContext.Current.CancellationToken);

        var result = await this._sut.SetLevelingSettings(_guildId, _modId, LevelSettings.Base, 30,
            TestContext.Current.CancellationToken);

        result.ShouldSucceed();

        var settings = await this._sut.GetLevelingSettings(_guildId, TestContext.Current.CancellationToken)
            .ShouldSucceed();
        settings.Base.Value.ShouldBe(30);
    }

    [Fact]
    public async Task CacheInvalidated_AfterSuccessfulWrite()
    {
        (await this._sut.GetLevelingSettings(_guildId, TestContext.Current.CancellationToken)).ShouldSucceed().Base
            .Value.ShouldBe(15);

        await this._sut.SetLevelingSettings(_guildId, _modId, LevelSettings.Base, 99,
            TestContext.Current.CancellationToken);

        (await this._sut.GetLevelingSettings(_guildId, TestContext.Current.CancellationToken)).ShouldSucceed().Base
            .Value.ShouldBe(99);
    }

    [Fact]
    public async Task TwoGuilds_IndependentSettings_NoInterference()
    {
        var guildB = new GuildId(2UL);

        await this._sut.SetLevelingSettings(_guildId, _modId, LevelSettings.Base, 100,
            TestContext.Current.CancellationToken);
        await this._sut.SetLevelingSettings(guildB, _modId, LevelSettings.Base, 200,
            TestContext.Current.CancellationToken);

        (await this._sut.GetLevelingSettings(_guildId, TestContext.Current.CancellationToken)).ShouldSucceed().Base
            .Value.ShouldBe(100);
        (await this._sut.GetLevelingSettings(guildB, TestContext.Current.CancellationToken)).ShouldSucceed().Base.Value
            .ShouldBe(200);
    }

    private static LevelingSettingEntry DefaultEntry()
        => new(XpTimeoutPeriod.Default, LevelScalingModifier.Default, LevelScalingBase.Default, XpGainAmount.Default);
}
