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
///     What adding diagnostics ignores reports. Moved from the integration project in spec 3.1 (plan rule 3): these pin rules, not storage, so they
///     run through the bridge over <c>FakeSettings</c>.
/// </summary>
public sealed class DiagnosticsIgnoresRulesTests : IAsyncLifetime
{
    private static readonly GuildId _guildId = new(1UL);
    private static readonly ModeratorId _modId = new(999UL);
    private readonly SettingsModule _sut = BridgeModules.Create();

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static DiagnosticsTarget Role(ulong id) => new DiagnosticsTarget.Role(new RoleId(id));

    private static DiagnosticsTarget Member(ulong id) => new DiagnosticsTarget.Member(new UserId(id));

    private Task<Fin<Write<IReadOnlyList<DiagnosticsTarget>>>> Add(params DiagnosticsTarget[] items)
        => this._sut.AddDiagnosticsIgnoredItemsAsync(_guildId, _modId, items, TestContext.Current.CancellationToken);

    private async Task<DiagnosticsTarget[]> Get(SettingsModule? sut = null)
        => (await (sut ?? this._sut)
            .GetDiagnosticsIgnoredItemsAsync(_guildId, TestContext.Current.CancellationToken)
            .ShouldSucceed()).ToArray();

    [Fact]
    public async Task Adding_a_mix_only_reports_the_new_items()
    {
        await this.Add(Role(10)).ShouldBeSaved();

        var added = await this.Add(Role(10), Role(11)).ShouldBeSaved();

        added.ShouldHaveSingleItem().ShouldBe(Role(11));
    }

    [Fact]
    public async Task Adding_nothing_is_not_modified()
        => (await this.Add()).ShouldBeUnchanged();
}
