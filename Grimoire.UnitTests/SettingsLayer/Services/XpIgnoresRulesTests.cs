// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Collections.Frozen;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;
using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using LanguageExt;

namespace Grimoire.UnitTests.SettingsLayer.Services;

/// <summary>
///     Which messages and members the XP exclusions leave out. Moved from the integration project in spec 3.1 (plan rule 3): these pin rules, not storage, so they
///     run through the bridge over <c>FakeSettings</c>.
/// </summary>
public sealed class XpIgnoresRulesTests : IAsyncLifetime
{
    private static readonly GuildId _guildId = new(1UL);
    private static readonly ModeratorId _modId = new(999UL);
    private static readonly UserId _userId = new(100UL);
    private static readonly ChannelId _channelId = new(200UL);
    private static readonly RoleId _roleId = new(300UL);
    private static readonly IReadOnlySet<RoleId> _noRoles = FrozenSet<RoleId>.Empty;
    private readonly SettingsModule _sut = BridgeModules.Create();

    public async ValueTask InitializeAsync()
        => await this._sut.SetModuleState(Module.Leveling, _guildId, _modId, true);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private Task<Fin<Write<IReadOnlySet<XpTarget>>>> Ignore(params XpTarget[] targets)
        => this._sut.IgnoreXpAsync(_guildId, _modId, targets.ToFrozenSet(), TestContext.Current.CancellationToken);

    private Task<Fin<Write<IReadOnlySet<XpTarget>>>> Unignore(params XpTarget[] targets)
        => this._sut.UnignoreXpAsync(_guildId, _modId, targets.ToFrozenSet(), TestContext.Current.CancellationToken);

    [Fact]
    public async Task UserIgnored_IsMessageIgnored_ReturnsTrue()
    {
        await Ignore(new XpTarget.Member(_userId));

        (await this._sut.IsMessageIgnored(_guildId, _userId, _noRoles, _channelId,
            cancellationToken: TestContext.Current.CancellationToken)).ShouldSucceed().ShouldBeTrue();
    }

    [Fact]
    public async Task ChannelIgnored_IsMessageIgnored_ReturnsTrue()
    {
        await Ignore(new XpTarget.Channel(_channelId));

        (await this._sut.IsMessageIgnored(_guildId, _userId, _noRoles, _channelId,
            cancellationToken: TestContext.Current.CancellationToken)).ShouldSucceed().ShouldBeTrue();
    }

    [Fact]
    public async Task ChannelIgnored_CoversItsThreads()
    {
        await Ignore(new XpTarget.Channel(_channelId));

        (await this._sut.IsMessageIgnored(_guildId, _userId, _noRoles, new ChannelId(201UL), _channelId,
            TestContext.Current.CancellationToken)).ShouldSucceed().ShouldBeTrue();
    }

    [Fact]
    public async Task RoleIgnored_IsMessageIgnored_ReturnsTrue()
    {
        await Ignore(new XpTarget.Role(_roleId));

        (await this._sut.IsMessageIgnored(_guildId, _userId, new System.Collections.Generic.HashSet<RoleId> { _roleId },
            _channelId, cancellationToken: TestContext.Current.CancellationToken)).ShouldSucceed().ShouldBeTrue();
    }

    [Fact]
    public async Task NoneIgnored_IsMessageIgnored_ReturnsFalse()
        => (await this._sut.IsMessageIgnored(_guildId, _userId, _noRoles, _channelId,
            cancellationToken: TestContext.Current.CancellationToken)).ShouldSucceed().ShouldBeFalse();

    [Fact]
    public async Task ChannelIgnored_IsMemberIgnored_ReturnsFalse()
    {
        await Ignore(new XpTarget.Channel(_channelId));

        (await this._sut.IsMemberIgnored(_guildId, _userId, _noRoles, TestContext.Current.CancellationToken))
            .ShouldSucceed().ShouldBeFalse();
    }

    [Fact]
    public async Task UserIgnored_IsMemberIgnored_ReturnsTrue()
    {
        await Ignore(new XpTarget.Member(_userId));

        (await this._sut.IsMemberIgnored(_guildId, _userId, _noRoles, TestContext.Current.CancellationToken))
            .ShouldSucceed().ShouldBeTrue();
        (await this._sut.IsMemberIgnored(_guildId, new UserId(101UL), _noRoles, TestContext.Current.CancellationToken))
            .ShouldSucceed().ShouldBeFalse();
    }

    [Fact]
    public async Task IgnoringNothing_IsUnchanged()
        => (await Ignore()).ShouldBeUnchanged();
}
