// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;
using LanguageExt;

namespace Grimoire.IntegrationTests.Database.SettingsLayer.Leveling;

/// <summary>The level rewards document through the live settings capability.</summary>
[Collection("Settings collection")]
public sealed class RewardsTests(SettingsTestsFactory factory) : IAsyncLifetime
{
    private static readonly GuildId _guildId = new(1UL);
    private static readonly ModeratorId _modId = new(999UL);
    private static readonly RoleId _roleId = new(300UL);

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync() => await factory.ResetDatabase();

    /// <summary>
    ///     Two removals of the same reward at once. One returns the role and the other is unchanged, decided
    ///     against the version each replaced, so a deleted role is never reported twice.
    /// </summary>
    [Fact]
    public async Task ConcurrentRemovals_OfTheSameReward_RemoveItOnce()
    {
        (
            await LiveSettingsFactory
                .Create(factory.ConnectionString)
                .Change<LevelRewards, RewardChange>(_guildId, _modId, rewards =>
                    rewards.Set(
                        new RewardEntry(_roleId, Level.FromDatabase(5), Option<RewardMessage>.None)
                    )
                )
        ).ShouldBeSaved();

        var results = await Task.WhenAll(
            Enumerable
                .Range(0, 2)
                .Select(_ =>
                    LiveSettingsFactory
                        .Create(factory.ConnectionString)
                        .Change<LevelRewards, Set<RoleId>>(_guildId, _modId, rewards =>
                            rewards.Remove([_roleId])
                        )
                )
        );

        results.Count(result => result.ShouldSucceed() is Write<Set<RoleId>>.Saved).ShouldBe(1);
        results.Count(result => result.ShouldSucceed() is Write<Set<RoleId>>.Unchanged).ShouldBe(1);
    }
}
