// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Commands;
using Grimoire.Settings.Enums;

namespace Grimoire.Features.Leveling.Settings;

/// <summary>
///     The two leveling logs <c>/LevelSettings LogSet</c> and <c>RewardLogSet</c> point at a channel, through
///     <see cref="LogChannelSetting{RT}" />.
/// </summary>
public static class LevelLogs
{
    public static LogChannelKind LevelUp { get; } =
        new(GuildLogType.Leveling, "the level-up log", LogChannelKind.EmbedNeeds, GrimoireColor.DarkPurple);

    public static LogChannelKind Rewards { get; } =
        new(GuildLogType.LevelRewards, "the reward log", LogChannelKind.EmbedNeeds, GrimoireColor.DarkPurple);
}
