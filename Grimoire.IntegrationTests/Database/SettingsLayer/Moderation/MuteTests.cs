// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain;
using Grimoire.Settings.Rows;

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

    /// <summary>An Active mute row, as a test's setup (the AddMute bridge is gone, spec 3.7).</summary>
    private async Task SeedActiveMuteAsync(UserId user, GuildId guild, SinId sin)
    {
        var now = DateTimeOffset.UtcNow;
        await using var db = factory.CreateDbContext();
        db.Mutes.Add(new MuteRow
        {
            GuildId = guild,
            UserId = user,
            SinId = sin,
            ModeratorId = _modId,
            SetAt = now,
            EndTime = now.AddHours(1),
            State = nameof(ItemState.Active),
            ActivatedAt = now
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task GetAllMutes_ReturnsAllForGuild_IgnoresOtherGuilds()
    {
        var guildB = new GuildId(2UL);
        var userB = new UserId(101UL);

        await this.SeedActiveMuteAsync(_userId, _guildId, _sinId);
        await this.SeedActiveMuteAsync(userB, guildB, new SinId(2L));

        var mutes = await this._sut.GetAllMutes(_guildId, TestContext.Current.CancellationToken)
            .ToListAsync(TestContext.Current.CancellationToken);

        mutes.Count.ShouldBe(1);
        mutes.Single().UserId.ShouldBe(_userId);
    }

    [Fact]
    public async Task GetAllMutes_SameUserDifferentGuild_ExcludesOtherGuild()
    {
        var guildB = new GuildId(2UL);

        await this.SeedActiveMuteAsync(_userId, _guildId, _sinId);
        await this.SeedActiveMuteAsync(_userId, guildB, new SinId(2L));

        var mutes = await this._sut.GetAllMutes(_guildId, TestContext.Current.CancellationToken)
            .ToListAsync(TestContext.Current.CancellationToken);

        mutes.Count.ShouldBe(1);
        mutes.Single().UserId.ShouldBe(_userId);
        mutes.Single().GuildId.ShouldBe(_guildId);
    }

    [Fact]
    public async Task SetMuteRole_GetConfiguredReturnsRole()
    {
        await this._sut.SetModuleState(Module.Moderation, _guildId, _modId, true,
            TestContext.Current.CancellationToken);
        await this._sut.SetMuteRole(_guildId, _modId, _roleId, TestContext.Current.CancellationToken);

        var result = await this._sut.GetConfiguredMuteRole(_guildId, TestContext.Current.CancellationToken);

        result.ShouldSucceed().ShouldBe(_roleId);
    }

    [Fact]
    public async Task DisableMuteRole_GetConfiguredReturnsNone()
    {
        await this._sut.SetModuleState(Module.Moderation, _guildId, _modId, true,
            TestContext.Current.CancellationToken);
        await this._sut.SetMuteRole(_guildId, _modId, _roleId, TestContext.Current.CancellationToken);
        await this._sut.DisableMuteRole(_guildId, _modId, TestContext.Current.CancellationToken);

        var freshSut = SettingsModuleFactory.Create(factory.ConnectionString);
        var result = await freshSut.GetConfiguredMuteRole(_guildId, TestContext.Current.CancellationToken);

        result.ShouldSucceed().IsNone.ShouldBeTrue();
    }
}
