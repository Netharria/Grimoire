// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain.Documents;
using LanguageExt;

namespace Grimoire.IntegrationTests.Database.SettingsLayer.Leveling;

/// <summary>
///     The XP exclusions through the live settings capability, stored as one versioned document per guild. The
///     matching itself is unit-tested in <c>CollectionChangeTests</c>; these pin the storage and the race.
/// </summary>
[Collection("Settings collection")]
public sealed class XpIgnoresTests(SettingsTestsFactory factory) : IAsyncLifetime
{
    private static readonly GuildId _guildId = new(1UL);
    private static readonly ModeratorId _modId = new(999UL);
    private static readonly ChannelId _channelId = new(200UL);

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync() => await factory.ResetDatabase();

    private Task<Fin<Write<IReadOnlySet<XpTarget>>>> Ignore(
        ModeratorId by,
        params XpTarget[] targets
    ) =>
        LiveSettingsFactory
            .Create(factory.ConnectionString)
            .Change<XpExclusions, IReadOnlySet<XpTarget>>(_guildId, by, exclusions =>
                exclusions.Add(targets)
            );

    /// <summary>History is the document's versions, each with who and when.</summary>
    [Fact]
    public async Task EachChange_IsAVersion_WithWhoMadeIt()
    {
        (await this.Ignore(_modId, new XpTarget.Channel(_channelId))).ShouldBeSaved();
        (
            await LiveSettingsFactory
                .Create(factory.ConnectionString)
                .Change<XpExclusions, IReadOnlySet<XpTarget>>(
                    _guildId,
                    new ModeratorId(5UL),
                    exclusions => exclusions.Remove([new XpTarget.Channel(_channelId)])
                )
        ).ShouldBeSaved();

        var versions = await factory.Rows.Query<SettingsRows.StoredDocument>(
            SettingsRows.Versions(_guildId, SettingsDocument.XpExclusions)
        );
        versions
            .Select(row => (row.Version, row.SetBy, row.Value))
            .ShouldBe([
                (1, _modId, """{"Channels": {"200": "Never"}}"""),
                (2, new ModeratorId(5UL), "{}"),
            ]);
    }

    /// <summary>
    ///     Two moderators ignoring different members at once both land, and each write returns only its own
    ///     member, since what changed is decided against the version it replaced.
    /// </summary>
    [Fact]
    public async Task ConcurrentIgnores_BothLand_AndEachReportsOnlyItsOwn()
    {
        var members = Enumerable
            .Range(0, 2)
            .Select(index => new XpTarget.Member(new UserId(500UL + (ulong)index)))
            .ToArray();

        var results = await Task.WhenAll(members.Select(member => this.Ignore(_modId, member)));

        results
            .Select(result => result.ShouldBeSaved().ShouldHaveSingleItem())
            .ShouldBe(members, true);
        (
            await LiveSettingsFactory
                .Create(factory.ConnectionString)
                .ReadAsync<XpExclusions>(_guildId)
        ).Targets.ShouldBe(members, true);
    }
}
