// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;
using LanguageExt;

namespace Grimoire.IntegrationTests.Leveling;

/// <summary>Test reads and writes of the leveling settings documents, as the guild's owner, through the bot's cache.</summary>
internal static class LevelingSettings
{
    /// <summary>Sets the role's reward, with its message when one is given.</summary>
    public static Task AddRewardAsync(
        this GrimoireTestBot bot,
        ulong roleId,
        int level,
        string? message = null
    ) =>
        bot.UpdateSettingAsync<LevelRewards>(rewards =>
            rewards
                .Set(
                    new RewardEntry(
                        new RoleId(roleId),
                        Level.FromDatabase(level),
                        Prelude
                            .Optional(message)
                            .Map(text => RewardMessage.Create(text).ShouldSucceed())
                    )
                )
                .Document
        );

    /// <summary>The guild's rewards.</summary>
    public static async Task<IReadOnlySet<RewardEntry>> RewardsAsync(this GrimoireTestBot bot) =>
        (await bot.ReadSettingAsync<LevelRewards>()).Entries.ToHashSet();

    /// <summary>Leaves the targets out of XP gain.</summary>
    public static Task IgnoreXpAsync(
        this GrimoireTestBot bot,
        params IEnumerable<XpTarget> targets
    ) => bot.UpdateSettingAsync<XpExclusions>(exclusions => exclusions.Add(targets).Document);

    /// <summary>The targets left out of XP gain.</summary>
    public static async Task<IReadOnlySet<XpTarget>> IgnoredAsync(this GrimoireTestBot bot) =>
        (await bot.ReadSettingAsync<XpExclusions>()).Targets;

    /// <summary>Changes one level setting.</summary>
    public static Task SetLevelSettingAsync(
        this GrimoireTestBot bot,
        LevelSettings setting,
        int value
    )
    {
        var change = LevelSettingChange.Create(setting, value).ShouldSucceed();
        return bot.UpdateSettingAsync<LevelingConfig>(change.Apply);
    }

    /// <summary>The level settings, with their defaults filled in.</summary>
    public static async Task<LevelingSettingEntry> LevelSettingsAsync(this GrimoireTestBot bot) =>
        (await bot.ReadSettingAsync<LevelingConfig>()).Resolve();
}
