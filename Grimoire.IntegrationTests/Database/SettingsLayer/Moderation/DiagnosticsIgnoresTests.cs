// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Effects;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;

namespace Grimoire.IntegrationTests.Database.SettingsLayer.Moderation;

/// <summary>The diagnostics ignore list through the live settings capability, and its cache.</summary>
[Collection("Settings collection")]
public sealed class DiagnosticsIgnoresTests(SettingsTestsFactory factory) : IAsyncLifetime
{
    private static readonly GuildId _guildId = new(1UL);
    private static readonly ModeratorId _modId = new(999UL);

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync() => await factory.ResetDatabase();

    private static async Task<T> Run<T>(IO<T> io)
    {
        using var linked = LinkedEnvIO.To(TestContext.Current.CancellationToken);
        return await io.RunAsync(linked.Env);
    }

    [Fact]
    public async Task No_rows_read_as_the_empty_list() =>
        (
            await Run(
                LiveSettingsFactory
                    .Create(factory.ConnectionString)
                    .Read<DiagnosticsIgnoreList>(_guildId)
            )
        ).ShouldBe(DiagnosticsIgnoreList.Empty);

    /// <summary>Roles and members come back with their kinds from <c>jsonb</c>, with a fresh cache.</summary>
    [Fact]
    public async Task A_saved_list_survives_a_fresh_cache_with_its_roles_and_members()
    {
        var settings = LiveSettingsFactory.Create(factory.ConnectionString);
        await Run(
            settings.Update<DiagnosticsIgnoreList, Unit>(
                _guildId,
                _modId,
                DateTimeOffset.UtcNow,
                list =>
                    Fin.Succ(
                        (
                            list.Add([
                                new DiagnosticsTarget.Role(new RoleId(10)),
                                new DiagnosticsTarget.Member(new UserId(20)),
                            ]).Document,
                            Unit.Default
                        )
                    )
            )
        );

        var read = await Run(
            LiveSettingsFactory
                .Create(factory.ConnectionString)
                .Read<DiagnosticsIgnoreList>(_guildId)
        );

        read.Roles.ShouldBe([new RoleId(10)]);
        read.Members.ShouldBe([new UserId(20)]);
    }
}
