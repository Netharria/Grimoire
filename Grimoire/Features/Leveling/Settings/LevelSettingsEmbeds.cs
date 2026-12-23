// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.Commands;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Boundary;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Values;
using Grimoire.Settings.Enums;

namespace Grimoire.Features.Leveling.Settings;

/// <summary><c>/LevelSettings</c>'s replies: the view and a setting's change. Pure.</summary>
public static class LevelSettingsEmbeds
{
    public const string SettingsTitle = "Current Level System Settings";

    /// <summary><c>/LevelSettings View</c>: whether the module is on, each setting by what it does, and both logs.</summary>
    [Pure]
    public static Reply Settings(bool enabled, LevelingSettingEntry settings, ChannelLine levelUp,
        ChannelLine rewards) =>
        Reply.Of(GrimoireColor.DarkPurple,
            $"**Module Enabled:** {enabled}\n"
            + $"**XP per message:** {settings.Amount}\n"
            + $"**XP cooldown:** {Minutes(settings.XpTimeoutPeriod)}\n"
            + $"**Level base:** {settings.Base}\n"
            + $"**Level modifier:** {settings.Modifier}\n"
            + $"**Level-up log:** {ChannelLine.Text(levelUp)}\n"
            + $"**Reward log:** {ChannelLine.Text(rewards)}",
            SettingsTitle);

    /// <summary>
    ///     <c>/LevelSettings Set</c>'s reply: green and posted to the mod log with who set it when it changed; yellow,
    ///     saying it's already so, when it didn't.
    /// </summary>
    [Pure]
    public static Reply SettingSet(ModeratorCall call, LevelSettingChange change, bool changed)
    {
        var (subject, value) = Describe(change);
        return changed
            ? Reply.Of(GrimoireColor.Green, $"{Capitalized(subject)} is now {value}.").Logged(GuildLogMessage.Text(
                call.Guild, GuildLogType.Moderation, call.At,
                $"{MentionText.Of(call.Acting.Moderator)} set {subject} to {value}.",
                GrimoireColor.DarkPurple))
            : Reply.Of(GrimoireColor.Yellow, $"{Capitalized(subject)} is already {value}.");
    }

    /// <summary>The setting as <c>View</c> names it, and its value as a reader would say it.</summary>
    [Pure]
    public static (string Subject, string Value) Describe(LevelSettingChange change) => change switch
    {
        LevelSettingChange.Cooldown cooldown => ("the XP cooldown", Minutes(cooldown.Value)),
        LevelSettingChange.Amount amount => ("XP per message", amount.Value.ToString()),
        LevelSettingChange.Base levelBase => ("the level base", levelBase.Value.ToString()),
        LevelSettingChange.Modifier modifier => ("the level modifier", modifier.Value.ToString())
    };

    [Pure]
    private static string Minutes(XpTimeoutPeriod period)
    {
        var minutes = period.Value.TotalMinutes;
        return $"{minutes.ToString("0.##", CultureInfo.InvariantCulture)} minute{(minutes == 1 ? "" : "s")}";
    }

    [Pure]
    private static string Capitalized(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
