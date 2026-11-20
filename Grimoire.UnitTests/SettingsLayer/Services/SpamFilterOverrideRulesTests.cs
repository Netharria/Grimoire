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
///     A channel's own spam filter override. Moved from the integration project in spec 3.1 (plan rule 3): these pin rules, not storage, so they
///     run through the bridge over <c>FakeSettings</c>.
/// </summary>
public sealed class SpamFilterOverrideRulesTests : IAsyncLifetime
{
    private static readonly GuildId _guildId = new(1UL);
    private static readonly ModeratorId _modId = new(999UL);
    private static readonly ChannelId _channelId = new(200UL);
    private readonly SettingsModule _sut = BridgeModules.Create();

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task NoOverride_ReturnsNone()
    {
        var result = await this._sut
            .GetSpamFilterOverrideAsync(_guildId, _channelId, TestContext.Current.CancellationToken).ShouldSucceed();

        result.ShouldBe(Option<SpamFilterOverrideOption>.None);
    }

    [Fact]
    public async Task AlwaysFilter_ReturnsAlwaysFilter()
    {
        await this._sut.SetSpamFilterOverrideAsync(_channelId, _guildId, _modId, SpamFilterOverrideOption.AlwaysFilter,
            TestContext.Current.CancellationToken);

        var result = await this._sut
            .GetSpamFilterOverrideAsync(_guildId, _channelId, TestContext.Current.CancellationToken).ShouldSucceed();

        result.ShouldBe(Some(SpamFilterOverrideOption.AlwaysFilter));
    }

    [Fact]
    public async Task NeverFilter_ReturnsNeverFilter()
    {
        await this._sut.SetSpamFilterOverrideAsync(_channelId, _guildId, _modId, SpamFilterOverrideOption.NeverFilter,
            TestContext.Current.CancellationToken);

        var result = await this._sut
            .GetSpamFilterOverrideAsync(_guildId, _channelId, TestContext.Current.CancellationToken).ShouldSucceed();

        result.ShouldBe(Some(SpamFilterOverrideOption.NeverFilter));
    }
}
