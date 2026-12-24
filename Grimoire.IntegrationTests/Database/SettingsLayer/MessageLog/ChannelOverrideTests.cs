// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain.Documents;

namespace Grimoire.IntegrationTests.Database.SettingsLayer.MessageLog;

/// <summary>The message log's channel overrides through the live settings capability and its cache.</summary>
[Collection("Settings collection")]
public sealed class ChannelOverrideTests(SettingsTestsFactory factory) : IAsyncLifetime
{
    private static readonly GuildId _guildId = new(1UL);
    private static readonly ModeratorId _modId = new(999UL);
    private static readonly ChannelId _channelId = new(200UL);

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync() => await factory.ResetDatabase();

    private static Func<MessageLogOverrides, MessageLogOverrides> Set(ChannelRule option) =>
        overrides => overrides.With(_channelId, option);

    [Fact]
    public async Task ShouldLogMessage_SameChannelDifferentGuild_DoesNotAffectResult()
    {
        var guildB = new GuildId(2UL);
        (
            await LiveSettingsFactory
                .Create(factory.ConnectionString)
                .Update(guildB, _modId, Set(ChannelRule.Never))
        ).ShouldBeSaved();

        var overrides = await LiveSettingsFactory
            .Create(factory.ConnectionString)
            .ReadAsync<MessageLogOverrides>(_guildId);

        overrides.ShouldLog(_channelId, new Dictionary<ChannelId, ChannelId?>()).ShouldBeTrue();
    }

    /// <summary>
    ///     A version written straight to the database (as an edit by hand would be) is what a fresh cache reads: the
    ///     latest version decides, not the newest row per channel.
    /// </summary>
    [Fact]
    public async Task TheLatestVersion_Decides()
    {
        await SettingsRows.AddNextVersion(
            factory.Rows,
            _guildId,
            MessageLogOverrides.Empty.With(_channelId, ChannelRule.Always)
        );
        await SettingsRows.AddNextVersion(
            factory.Rows,
            _guildId,
            MessageLogOverrides.Empty.With(_channelId, ChannelRule.Never)
        );

        var overrides = await LiveSettingsFactory
            .Create(factory.ConnectionString)
            .ReadAsync<MessageLogOverrides>(_guildId);

        overrides.ShouldLog(_channelId, new Dictionary<ChannelId, ChannelId?>()).ShouldBeFalse();
    }

    /// <summary>
    ///     An unchanged write still refreshes the cache with the version it read, so a direct edit becomes visible.
    /// </summary>
    [Fact]
    public async Task AnUnchangedWrite_StillRefreshesTheCache()
    {
        var settings = LiveSettingsFactory.Create(factory.ConnectionString);
        (await settings.Update(_guildId, _modId, Set(ChannelRule.Always))).ShouldBeSaved();
        (await settings.ReadAsync<MessageLogOverrides>(_guildId))
            .For(_channelId)
            .ShouldBe(ChannelRule.Always);
        await SettingsRows.AddNextVersion(
            factory.Rows,
            _guildId,
            MessageLogOverrides.Empty.With(_channelId, ChannelRule.Never)
        );

        (await settings.Update(_guildId, _modId, Set(ChannelRule.Never))).ShouldBeUnchanged();

        (await settings.ReadAsync<MessageLogOverrides>(_guildId))
            .For(_channelId)
            .ShouldBe(ChannelRule.Never);
    }
}
