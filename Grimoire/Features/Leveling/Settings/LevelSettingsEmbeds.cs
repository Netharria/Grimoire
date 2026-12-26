// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using Grimoire.Features.Shared.Commands;
using Grimoire.Functional.Boundary;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Values;

namespace Grimoire.Features.Leveling.Settings;

/// <summary><c>/LevelSettings</c>'s replies: the view and a setting's change. Pure.</summary>
public static class LevelSettingsEmbeds
{
    public const string SettingsTitle = "Current Level System Settings";

    /// <summary><c>/LevelSettings View</c>: whether the module is on, each setting by what it does, and both logs.</summary>
    [Pure]
    public static Reply Settings(
        bool enabled,
        LevelingSettingEntry settings,
        ChannelLine levelUp,
        ChannelLine rewards
    ) =>
        Reply.Of(
            GrimoireColor.DarkPurple,
            $"**Module Enabled:** {enabled}\n"
                + $"**XP per message:** {settings.Amount}\n"
                + $"**XP cooldown:** {Minutes(settings.XpTimeoutPeriod)}\n"
                + $"**Level base:** {settings.Base}\n"
                + $"**Level modifier:** {settings.Modifier}\n"
                + $"**Level-up log:** {ChannelLine.Text(levelUp)}\n"
                + $"**Reward log:** {ChannelLine.Text(rewards)}",
            SettingsTitle
        );

    [Pure]
    public static string Minutes(XpTimeoutPeriod period)
    {
        var minutes = period.Value.TotalMinutes;
        return $"{minutes.ToString("0.##", CultureInfo.InvariantCulture)} minute{(minutes == 1 ? "" : "s")}";
    }
}
