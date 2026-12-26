// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain.Documents;

namespace Grimoire.UnitTests.SettingsLayer.Domain;

/// <summary>The leveling document's two logs.</summary>
public sealed class LevelingConfigTests
{
    private static readonly ChannelId _levelUps = new(7);
    private static readonly ChannelId _rewards = new(8);

    private static ILogChannelDocument<LevelingConfig> Logs(LevelingConfig config) => config;

    [Fact]
    public void EachLog_ReadsItsOwnChannel()
    {
        var config = new LevelingConfig { LogChannel = _levelUps, RewardLogChannel = _rewards };

        Logs(config).LogChannel(GuildLogType.Leveling).ShouldBe(_levelUps);
        Logs(config).LogChannel(GuildLogType.LevelRewards).ShouldBe(_rewards);
    }

    [Fact]
    public void SettingOneLog_LeavesTheOther()
    {
        var config = new LevelingConfig { LogChannel = _levelUps };

        Logs(config)
            .WithLogChannel(GuildLogType.LevelRewards, _rewards)
            .ShouldBe(new LevelingConfig { LogChannel = _levelUps, RewardLogChannel = _rewards });
        Logs(config).WithLogChannel(GuildLogType.Leveling, null).ShouldBe(LevelingConfig.Empty);
    }

    [Fact]
    public void TheStoredLogChannel_IsTheLevelUpLog() =>
        SettingsJson
            .Parse<LevelingConfig>("""{"LogChannel":"7"}""")
            .ShouldBe(new LevelingConfig { LogChannel = _levelUps });

    [Fact]
    public void TheRewardLog_IsStoredUnderItsOwnName()
    {
        var json = SettingsJson.Serialize(new LevelingConfig { RewardLogChannel = _rewards });

        json.ShouldBe("""{"RewardLogChannel":"8"}""");
        SettingsJson.Parse<LevelingConfig>(json).RewardLogChannel.ShouldBe(_rewards);
    }

    [Fact]
    public void BothLogs_BelongToTheLevelingModuleAndDocument()
    {
        GuildLogType.LevelRewards.GetLogTypeModule().ShouldBe(Module.Leveling);
        GuildLogType.LevelRewards.Document().ShouldBe(SettingsDocument.Leveling);
    }
}
