// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text;
using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Features.Shared.SettingsCleanup;
using Grimoire.Functional.Discord;
using Grimoire.Settings.Enums;
using LanguageExt;

namespace Grimoire.Features.Shared.Diagnostics;

/// <summary>
///     The settings check's part of the report: a line per problem with its fix, and a line for the settings naming
///     deleted things, which the attached report lists with their ids. Pure.
/// </summary>
public static class SettingsDiagnosticsEmbeds
{
    public const string NothingSetUp = "Nothing set up to check.";
    public const string NoProblems = "No problems found.";

    /// <summary>
    ///     A module's section other than Moderation's: its problems and leftovers, "No problems found." when it has
    ///     settings and none is wrong, "Nothing set up to check." when it has none.
    /// </summary>
    [Pure]
    public static ModuleDiagnosis Module(Module module, GuildState state, SettingsResult settings)
    {
        var mine = settings.For(module);
        var anything = state.References.Exists(reference => reference.Module == module);
        return new ModuleDiagnosis(
            Section(module, mine, anything, TextStyle.Markdown),
            Section(module, mine, anything, TextStyle.File(state.Layout)));
    }

    /// <summary>Moderation's section with its settings' part appended: the public ban log and the ignore list's leftovers.</summary>
    [Pure]
    public static ModuleDiagnosis WithModeration(ModuleDiagnosis moderation, GuildState state, SettingsResult settings)
    {
        var mine = settings.For(Settings.Enums.Module.Moderation);
        return mine.Problems == 0 && mine.Leftovers.IsEmpty
            ? moderation
            : new ModuleDiagnosis(
                moderation.Embed.Append(Part(Settings.Enums.Module.Moderation, mine, TextStyle.Markdown)),
                moderation.File.Append(Part(Settings.Enums.Module.Moderation, mine, TextStyle.File(state.Layout))));
    }

    [Pure]
    private static DiagnosticsSection Section(Module module, SettingsResult result, bool anything, TextStyle style)
    {
        var part = Part(module, result, style);
        return part with
        {
            Summary = part.Summary.Length > 0 ? part.Summary : anything ? NoProblems : NothingSetUp
        };
    }

    /// <summary>The problems and leftovers alone: an empty summary when there are none.</summary>
    [Pure]
    private static DiagnosticsSection Part(Module module, SettingsResult result, TextStyle style)
    {
        var lines = Lines(result, style);
        var leftovers = LeftoverLine(result.Leftovers);
        var summary = string.Join("\n", lines.Map(line => $"- {line}")
                                        + (leftovers.Length > 0 ? Seq($"- {leftovers}") : []));
        return new DiagnosticsSection(module, result.Problems, result.Automatic,
            result.Setup.Map(DiagnosticsTelemetry.KindOf) + result.Findings.Map(finding =>
                DiagnosticsTelemetry.KindOf(finding.Kind)),
            summary, Details(module, result, style));
    }

    /// <summary>A line per problem, setup problems first, each with its fix.</summary>
    [Pure]
    public static Seq<string> Lines(SettingsResult result, TextStyle style) =>
        result.Setup.Map(finding => Setup(finding, style)) + result.Findings.Map(finding => Line(finding, style));

    /// <summary>The lines only people can act on: every setup problem and each finding that isn't automatic.</summary>
    [Pure]
    public static Seq<string> ByHand(SettingsResult result, TextStyle style) =>
        result.Setup.Map(finding => Setup(finding, style))
        + result.Findings.Filter(finding => finding.Remedy is not Remedy.Automatic).Map(finding => Line(finding, style));

    [Pure]
    private static string Setup(SettingsSetupFinding finding, TextStyle style) => finding switch
    {
        SettingsSetupFinding.LevelingBotMissingManageRoles =>
            $"I don't have {style.Bold("Manage Roles")}, so I can't give the level rewards. {style.Italic("By hand:")} "
            + $"give my role {style.Bold("Manage Roles")} in Server Settings > Roles.",
        _ => throw new UnreachableException($"Unhandled setup finding {finding}.")
    };

    /// <summary>The problem, then "*Automatic:* run `/Diagnostics Fix`." or "*By hand:*" and the fix.</summary>
    [Pure]
    public static string Line(SettingFinding finding, TextStyle style)
    {
        var problem = finding switch
        {
            SettingFinding.LogChannelGone(var log) => $"The {LogNames.Bare(log.Type)}'s channel no longer exists.",
            SettingFinding.LogChannelCannotHoldMessages(var log, var channel) =>
                $"The {LogNames.Bare(log.Type)} is set to {style.Channel(channel.Id)}, a {Kind(channel.Type)}, which "
                + "can't hold messages.",
            SettingFinding.LogChannelCannotPost(var log, var channel, var missing, _) =>
                $"I can't post {LogNames.Of(log.Type)} in {style.Channel(channel.Id)}: I need "
                + $"{Remedies.Names(missing, style)} there.",
            SettingFinding.UserCommandChannelGone => "The user command channel no longer exists.",
            SettingFinding.RewardRoleManaged(var reward, var role) =>
                $"{style.Role(role)} (the level {reward.Level} reward) is managed by an integration, so nobody can give "
                + "it.",
            SettingFinding.RewardRoleAboveBot(var reward, var role) =>
                $"I can't give {style.Role(role)} (the level {reward.Level} reward): it's at or above my highest role.",
            _ => throw new UnreachableException($"Unhandled setting finding {finding}.")
        };
        var fix = finding switch
        {
            { Remedy: Remedy.Automatic } => $"{style.Italic("Automatic:")} run {style.Code("/Diagnostics Fix")}.",
            SettingFinding.RewardRoleAboveBot(_, var role) =>
                $"{style.Italic("By hand:")} in Server Settings > Roles, drag my role above {style.Role(role)}.",
            _ => $"{style.Italic("By hand:")} {Remedies.Text(finding.Remedy, None, style)}"
        };
        return $"{problem} {fix}";
    }

    /// <summary>"2 settings name channels or roles that no longer exist: 1 reward, 1 XP exclusion. They do nothing."</summary>
    [Pure]
    public static string LeftoverLine(Seq<SettingReference> leftovers)
    {
        if (leftovers.IsEmpty)
            return string.Empty;

        var kinds = toSeq(leftovers.GroupBy(Noun).Select(group => DiagnosticsEmbeds.Count(group.Count(), group.Key)));
        return leftovers.Count == 1
            ? $"1 setting names a channel or role that no longer exists: {string.Join(", ", kinds)}. It does nothing."
            : $"{leftovers.Count} settings name channels or roles that no longer exist: {string.Join(", ", kinds)}. "
              + "They do nothing.";
    }

    /// <summary>The attached report's part: the problems, then the leftovers by id.</summary>
    [Pure]
    private static string Details(Module module, SettingsResult result, TextStyle style)
    {
        if (result.Leftovers.IsEmpty)
            return string.Empty;

        var text = new StringBuilder(DiagnosticsEmbeds.Heading($"{DiagnosticsEmbeds.Name(module)}: left over"));
        foreach (var leftover in result.Leftovers)
            text.Append("- ").Append(Leftover(leftover, style)).Append('\n');
        return text.Append('\n').ToString();
    }

    /// <summary>"Reward at level 20: role `123456` (deleted)".</summary>
    [Pure]
    public static string Leftover(SettingReference reference, TextStyle style) => reference switch
    {
        SettingReference.Reward(var role, var level) =>
            $"Reward at level {level}: role {style.Code(role.Value.ToString())} (deleted)",
        SettingReference.Entry(var collection, EntryTarget.Channel(var channel)) =>
            $"{Title(collection)}: channel {style.Code(channel.Value.ToString())} (deleted)",
        SettingReference.Entry(var collection, EntryTarget.Role(var role)) =>
            $"{Title(collection)}: role {style.Code(role.Value.ToString())} (deleted)",
        _ => throw new UnreachableException($"A {reference.GetType().Name} isn't left over.")
    };

    [Pure]
    private static string Noun(SettingReference reference) => reference switch
    {
        SettingReference.Reward => "reward",
        SettingReference.Entry(var collection, _) => collection switch
        {
            SettingsCollection.MessageLogOverrides => "message log override",
            SettingsCollection.SpamFilterOverrides => "spam filter override",
            SettingsCollection.XpExclusions => "XP exclusion",
            SettingsCollection.DiagnosticsIgnores => "ignored role",
            _ => throw new UnreachableException($"Unhandled collection {collection}.")
        },
        _ => "setting"
    };

    [Pure]
    private static string Title(SettingsCollection collection) => collection switch
    {
        SettingsCollection.MessageLogOverrides => "Message log override",
        SettingsCollection.SpamFilterOverrides => "Spam filter override",
        SettingsCollection.XpExclusions => "XP exclusion",
        SettingsCollection.DiagnosticsIgnores => "Ignored by the diagnostics",
        _ => throw new UnreachableException($"Unhandled collection {collection}.")
    };

    [Pure]
    private static string Kind(DiscordChannelType type) => type switch
    {
        DiscordChannelType.Category => "category",
        DiscordChannelType.GuildForum => "forum",
        DiscordChannelType.GuildMedia => "media channel",
        DiscordChannelType.Directory => "directory channel",
        _ => "channel"
    };
}
