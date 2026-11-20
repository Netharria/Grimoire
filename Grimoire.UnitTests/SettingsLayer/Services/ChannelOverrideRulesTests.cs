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
///     How a message log override is found through a channel's parents. Moved from the integration project in spec 3.1 (plan rule 3): these pin rules, not storage, so they
///     run through the bridge over <c>FakeSettings</c>.
/// </summary>
public sealed class ChannelOverrideRulesTests : IAsyncLifetime
{
    private static readonly GuildId _guildId = new(1UL);
    private static readonly ModeratorId _modId = new(999UL);
    private static readonly ChannelId _channelId = new(200UL);
    private readonly SettingsModule _sut = BridgeModules.Create();

    public async ValueTask InitializeAsync()
        => await this._sut.SetModuleState(Module.MessageLog, _guildId, _modId, true);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task AlwaysLog_Override_ReturnsTrue()
    {
        await this._sut.SetChannelLogOverride(_channelId, _guildId, _modId, MessageLogOverrideOption.AlwaysLog,
            TestContext.Current.CancellationToken);

        var result = await this._sut.ShouldLogMessage(_channelId, _guildId, new Dictionary<ChannelId, ChannelId?>(),
            TestContext.Current.CancellationToken).ShouldSucceed();

        result.ShouldBeTrue();
    }

    [Fact]
    public async Task NeverLog_Override_ReturnsFalse()
    {
        await this._sut.SetChannelLogOverride(_channelId, _guildId, _modId, MessageLogOverrideOption.NeverLog,
            TestContext.Current.CancellationToken);

        var result = await this._sut.ShouldLogMessage(_channelId, _guildId, new Dictionary<ChannelId, ChannelId?>(),
            TestContext.Current.CancellationToken).ShouldSucceed();

        result.ShouldBeFalse();
    }

    [Fact]
    public async Task Inherit_ParentAlwaysLog_ReturnsTrue()
    {
        var parentChannelId = new ChannelId(201UL);
        await this._sut.SetChannelLogOverride(parentChannelId, _guildId, _modId, MessageLogOverrideOption.AlwaysLog,
            TestContext.Current.CancellationToken);

        var channelNodes = new Dictionary<ChannelId, ChannelId?> { [_channelId] = parentChannelId };
        var result = await this._sut
            .ShouldLogMessage(_channelId, _guildId, channelNodes, TestContext.Current.CancellationToken)
            .ShouldSucceed();

        result.ShouldBeTrue();
    }

    /// <remarks>Cases: LOG-24.</remarks>
    [Fact]
    public async Task Inherit_ParentNeverLog_ReturnsFalse()
    {
        var parentChannelId = new ChannelId(201UL);
        await this._sut.SetChannelLogOverride(parentChannelId, _guildId, _modId, MessageLogOverrideOption.NeverLog,
            TestContext.Current.CancellationToken);

        var channelNodes = new Dictionary<ChannelId, ChannelId?> { [_channelId] = parentChannelId };
        var result = await this._sut
            .ShouldLogMessage(_channelId, _guildId, channelNodes, TestContext.Current.CancellationToken)
            .ShouldSucceed();

        result.ShouldBeFalse();
    }

    [Fact]
    public async Task Inherit_NoParent_ReturnsTrue()
    {
        var result = await this._sut.ShouldLogMessage(_channelId, _guildId, new Dictionary<ChannelId, ChannelId?>(),
            TestContext.Current.CancellationToken).ShouldSucceed();

        result.ShouldBeTrue();
    }

    /// <remarks>Cases: LOG-24.</remarks>
    [Fact]
    public async Task DeepHierarchy_Inherit_Inherit_AlwaysLog()
    {
        var mid = new ChannelId(201UL);
        var root = new ChannelId(202UL);
        await this._sut.SetChannelLogOverride(root, _guildId, _modId, MessageLogOverrideOption.AlwaysLog,
            TestContext.Current.CancellationToken);

        var channelNodes = new Dictionary<ChannelId, ChannelId?> { [_channelId] = mid, [mid] = root };
        var result = await this._sut
            .ShouldLogMessage(_channelId, _guildId, channelNodes, TestContext.Current.CancellationToken)
            .ShouldSucceed();

        result.ShouldBeTrue();
    }
}
