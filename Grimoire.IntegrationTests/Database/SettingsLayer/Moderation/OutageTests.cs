// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Collections.Frozen;
using Grimoire.Settings.Domain.Documents;

namespace Grimoire.IntegrationTests.Database.SettingsLayer.Moderation;

/// <summary>
///     The methods that return a <c>Fin</c> report an outage as a failure, never throwing. Each call goes
///     through a module whose database is down.
/// </summary>
[Collection("Settings collection")]
public sealed class OutageTests(SettingsTestsFactory factory) : IAsyncLifetime
{
    private static readonly GuildId _guildId = new(1UL);
    private static readonly ModeratorId _modId = new(999UL);
    private static readonly UserId _userId = new(100UL);
    private static readonly ChannelId _channelId = new(200UL);
    private readonly SettingsModule _down = SettingsModuleFactory.Create(factory.ConnectionString, () => true);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;
    public async ValueTask DisposeAsync() => await factory.ResetDatabase();

    [Fact]
    public async Task GetAllIgnoredItems_Fails()
        => (await this._down.GetAllIgnoredItems(_guildId, Token))
            .ShouldFail().ShouldBeOfType<Unavailable>();

    /// <summary>A failure, not "not ignored".</summary>
    [Fact]
    public async Task IsMessageIgnored_Fails()
        => (await this._down.IsMessageIgnored(_guildId, _userId, new HashSet<RoleId>(), _channelId,
                cancellationToken: Token))
            .ShouldFail().ShouldBeOfType<Unavailable>();

    [Fact]
    public async Task IsMemberIgnored_Fails()
        => (await this._down.IsMemberIgnored(_guildId, _userId, new HashSet<RoleId>(), Token))
            .ShouldFail().ShouldBeOfType<Unavailable>();

    [Fact]
    public async Task IgnoreXp_Fails()
        => (await this._down.IgnoreXpAsync(_guildId, _modId,
                new XpTarget[] { new XpTarget.Member(_userId) }.ToFrozenSet(), Token))
            .ShouldFail().ShouldBeOfType<Unavailable>();
}
