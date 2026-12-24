// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;

namespace Grimoire.IntegrationTests.Database.SettingsLayer.ModuleState;

/// <summary>
///     The Modules document through the live settings capability: an unchanged write stores nothing, the latest
///     version decides what is unchanged, and a write is seen at once through the cache.
/// </summary>
[Collection("Settings collection")]
public sealed class SetModuleStateTests(SettingsTestsFactory factory) : IAsyncLifetime
{
    private static readonly GuildId _guildId = new(1UL);
    private static readonly ModeratorId _modId = new(999UL);
    private readonly ISettingsIO _settings = LiveSettingsFactory.Create(factory.ConnectionString);

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync() => await factory.ResetDatabase();

    private Task<Fin<Write<ModuleStates>>> SetLeveling(bool enabled) =>
        this._settings.Update<ModuleStates>(_guildId, _modId, modules =>
            modules.With(ToggleableModule.Leveling, enabled)
        );

    private Task<long> Versions() =>
        factory.Rows.Single<long>(SettingsRows.VersionCount(_guildId, SettingsDocument.Modules));

    [Fact]
    public async Task RedundantEnable_ReturnsUnchanged_NoNewRow()
    {
        (await this.SetLeveling(true)).ShouldBeSaved();

        (await this.SetLeveling(true)).ShouldBeUnchanged();

        (await this.Versions()).ShouldBe(1);
    }

    [Fact]
    public async Task RedundantDisable_OfAnUntouchedGuild_StoresNothing()
    {
        (await this.SetLeveling(false)).ShouldBeUnchanged();

        (await this.Versions()).ShouldBe(0);
    }

    [Fact]
    public async Task SetGuildSetting_MultipleRows_LatestDeterminesRedundancy()
    {
        await SettingsRows.AddNextVersion(
            factory.Rows,
            _guildId,
            new ModuleStates { Leveling = true },
            _modId,
            DateTimeOffset.UtcNow.AddHours(-2)
        );
        await SettingsRows.AddNextVersion(
            factory.Rows,
            _guildId,
            ModuleStates.Empty,
            _modId,
            DateTimeOffset.UtcNow.AddHours(-1)
        );

        (await this.SetLeveling(false)).ShouldBeUnchanged();
    }

    [Fact]
    public async Task CacheCleared_AfterModuleStateChange()
    {
        (await this.SetLeveling(true)).ShouldBeSaved();
        (await this._settings.ReadAsync<ModuleStates>(_guildId))
            .IsEnabled(Module.Leveling)
            .ShouldBeTrue();

        (await this.SetLeveling(false)).ShouldBeSaved();

        (await this._settings.ReadAsync<ModuleStates>(_guildId))
            .IsEnabled(Module.Leveling)
            .ShouldBeFalse();
    }
}
