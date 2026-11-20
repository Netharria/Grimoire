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
///     The General module, which is always on. Moved from the integration project in spec 3.1 (plan rule 3): these pin rules, not storage, so they
///     run through the bridge over <c>FakeSettings</c>.
/// </summary>
public sealed class ModuleStateRulesTests : IAsyncLifetime
{
    private static readonly GuildId _guildId = new(1UL);
    private static readonly ModeratorId _modId = new(999UL);
    private readonly SettingsModule _sut = BridgeModules.Create();

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task GeneralModule_AlwaysEnabled()
    {
        (await this._sut.IsModuleEnabled(Module.General, _guildId, TestContext.Current.CancellationToken))
            .ShouldSucceed().ShouldBeTrue();

        var result = await this._sut.SetModuleState(Module.General, _guildId, _modId, true,
            TestContext.Current.CancellationToken);

        result.ShouldFail().ShouldBeOfType<Invalid>();
    }

    [Fact]
    public async Task GeneralModule_SetState_HasCorrectErrorCode()
    {
        var result = await this._sut.SetModuleState(Module.General, _guildId, _modId, true,
            TestContext.Current.CancellationToken);

        var invalid = result.ShouldFail().ShouldBeOfType<Invalid>();
        invalid.Message.ShouldBe("Cannot disable the general module.");
    }
}
