// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

using Grimoire.IntegrationTests.Database.SettingsLayer;

namespace Grimoire.IntegrationTests.Database.SettingsLayer.Moderation;

[Collection("Settings collection")]
public sealed class MuteTests(SettingsTestsFactory factory) : IAsyncLifetime
{
    private static readonly GuildId _guildId = new(1UL);
    private static readonly ModeratorId _modId = new(999UL);
    private static readonly UserId _userId = new(100UL);
    private static readonly RoleId _roleId = new(300UL);
    private static readonly SinId _sinId = new(1L);
    private readonly SettingsModule _sut = SettingsModuleFactory.Create(factory.ConnectionString);

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;
    public async ValueTask DisposeAsync() => await factory.ResetDatabase();

    [Fact]
    public async Task AddMute_NewMember_InsertsRow()
    {
        var result = await this._sut.AddMute(_userId, _guildId, _modId, _sinId, DateTimeOffset.UtcNow.AddHours(1), null,
            TestContext.Current.CancellationToken);

        result.ShouldSucceed();

        await using var db = factory.CreateDbContext();
        var count = await db.Mutes.Where(x => x.UserId == _userId && x.GuildId == _guildId)
            .CountAsync(TestContext.Current.CancellationToken);
        count.ShouldBe(1);
    }

    [Fact]
    public async Task AddMute_ExistingMember_AppendsRow()
    {
        var newSinId = new SinId(2L);
        var newEndTime = DateTimeOffset.UtcNow.AddDays(1);

        await this._sut.AddMute(_userId, _guildId, _modId, _sinId, DateTimeOffset.UtcNow.AddHours(1), null,
            TestContext.Current.CancellationToken);
        var result = await this._sut.AddMute(_userId, _guildId, _modId, newSinId, newEndTime, null,
            TestContext.Current.CancellationToken);

        result.ShouldSucceed();

        await using var db = factory.CreateDbContext();
        var count = await db.Mutes.Where(x => x.UserId == _userId && x.GuildId == _guildId)
            .CountAsync(TestContext.Current.CancellationToken);
        count.ShouldBe(2);

        var latestMute = await db.Mutes
            .Where(x => x.UserId == _userId && x.GuildId == _guildId)
            .OrderByDescending(x => x.SetAt)
            .FirstAsync(TestContext.Current.CancellationToken);
        latestMute.EndTime.ShouldBe(newEndTime, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task GetAllMutes_ReturnsAllForGuild_IgnoresOtherGuilds()
    {
        var guildB = new GuildId(2UL);
        var userB = new UserId(101UL);

        await this._sut.AddMute(_userId, _guildId, _modId, _sinId, DateTimeOffset.UtcNow.AddHours(1), null,
            TestContext.Current.CancellationToken);
        await this._sut.AddMute(userB, guildB, _modId, new SinId(2L), DateTimeOffset.UtcNow.AddHours(1), null,
            TestContext.Current.CancellationToken);

        var mutes = await this._sut.GetAllMutes(_guildId, TestContext.Current.CancellationToken)
            .ToListAsync(TestContext.Current.CancellationToken);

        mutes.Count.ShouldBe(1);
        mutes.Single().UserId.ShouldBe(_userId);
    }

    public async Task GetAllMutes_SameUserDifferentGuild_ExcludesOtherGuild()
    {
        var guildB = new GuildId(2UL);

        await this._sut.AddMute(_userId, _guildId, _modId, _sinId, DateTimeOffset.UtcNow.AddHours(1), null,
            TestContext.Current.CancellationToken);
        await this._sut.AddMute(_userId, guildB, _modId, new SinId(2L), DateTimeOffset.UtcNow.AddHours(1), null,
            TestContext.Current.CancellationToken);

        var mutes = await this._sut.GetAllMutes(_guildId, TestContext.Current.CancellationToken)
            .ToListAsync(TestContext.Current.CancellationToken);

        mutes.Count.ShouldBe(1);
        mutes.Single().UserId.ShouldBe(_userId);
        mutes.Single().GuildId.ShouldBe(_guildId);
    }

    [Fact]
    public async Task ModuleDisabled_GetEffectiveMuteRole_ReturnsNull()
    {
        await this._sut.SetMuteRole(_guildId, _modId, _roleId, TestContext.Current.CancellationToken);

        var result = await this._sut.GetEffectiveMuteRole(_guildId, TestContext.Current.CancellationToken);

        result.ShouldSucceed().IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task SetMuteRole_ModuleEnabled_GetEffectiveReturnsRole()
    {
        await this._sut.SetModuleState(Module.Moderation, _guildId, _modId, true,
            TestContext.Current.CancellationToken);
        await this._sut.SetMuteRole(_guildId, _modId, _roleId, TestContext.Current.CancellationToken);

        var result = await this._sut.GetEffectiveMuteRole(_guildId, TestContext.Current.CancellationToken);

        result.ShouldSucceed().ShouldBe(_roleId);
    }

    [Fact]
    public async Task DisableMuteRole_GetEffectiveReturnsNull()
    {
        await this._sut.SetModuleState(Module.Moderation, _guildId, _modId, true,
            TestContext.Current.CancellationToken);
        await this._sut.SetMuteRole(_guildId, _modId, _roleId, TestContext.Current.CancellationToken);
        await this._sut.DisableMuteRole(_guildId, _modId, TestContext.Current.CancellationToken);

        var freshSut = SettingsModuleFactory.Create(factory.ConnectionString);
        var result = await freshSut.GetEffectiveMuteRole(_guildId, TestContext.Current.CancellationToken);

        result.ShouldSucceed().IsNone.ShouldBeTrue();
    }
}
