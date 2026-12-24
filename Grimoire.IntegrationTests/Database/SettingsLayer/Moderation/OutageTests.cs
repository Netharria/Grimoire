// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Capabilities;
using Grimoire.Settings.Domain.Documents;

namespace Grimoire.IntegrationTests.Database.SettingsLayer.Moderation;

/// <summary>
///     The live settings capability reports an outage as an <see cref="Unavailable" /> failure, never throwing.
///     Each call goes through a capability whose database is down.
/// </summary>
[Collection("Settings collection")]
public sealed class OutageTests(SettingsTestsFactory factory) : IAsyncLifetime
{
    private static readonly GuildId _guildId = new(1UL);
    private static readonly ModeratorId _modId = new(999UL);
    private readonly ISettingsIO _down = LiveSettingsFactory.Create(factory.ConnectionString, () =>
        true
    );

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync() => await factory.ResetDatabase();

    [Fact]
    public async Task ARead_Fails() =>
        (await SettingsDocuments.Run(this._down.Read<XpExclusions>(_guildId)))
            .ShouldFail()
            .ShouldBeOfType<Unavailable>();

    [Fact]
    public async Task AWrite_Fails() =>
        (
            await this._down.Change<XpExclusions, IReadOnlySet<XpTarget>>(
                _guildId,
                _modId,
                exclusions => exclusions.Add([new XpTarget.Member(new UserId(100UL))])
            )
        )
            .ShouldFail()
            .ShouldBeOfType<Unavailable>();
}
