// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared;
using Grimoire.Features.Shared.Commands;
using System.Globalization;
using Grimoire.Features.Leveling.Ignores;
using Grimoire.Features.Leveling.Settings;
using Grimoire.Functional.Boundary;
using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Functional.Discord;
using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;
using Grimoire.Settings.Enums;
using LanguageExt;

namespace Grimoire.Features.Leveling;

/// <summary>Leveling's posts, DMs and replies. Pure.</summary>
public static class LevelingEmbeds
{
    /// <summary>The level-up log's post.</summary>
    [Pure]
    public static GuildLogMessage LevelUp(MemberSnapshot member, Level level, DateTimeOffset at) =>
        GuildLogMessage.Embed(member.Guild, GuildLogType.Leveling, at, new DiscordEmbedBuilder()
            .WithColor(GrimoireColor.Purple)
            .WithAuthor(member.User.Username.Value)
            .WithDescription($"{MentionText.Of(member.User.Id)} has leveled to level {level}.")
            .WithFooter($"{member.User.Id.Value}")
            .WithTimestamp(at)
            .Build());

    /// <summary>The reward log's post: every role granted at once, in one line.</summary>
    [Pure]
    public static GuildLogMessage Earned(MemberSnapshot member, Seq<RoleId> granted, DateTimeOffset at) =>
        GuildLogMessage.Text(member.Guild, GuildLogType.LevelRewards, at,
            $"{MentionText.Of(member.User.Id)} has earned "
            + string.Join(' ', granted.Map(RoleExtensions.Mention)),
            GrimoireColor.DarkPurple, member.User.Username.Value, $"{member.User.Id.Value}");

    /// <summary>The DM sent with a reward that has a message. A typed <c>\n</c> becomes a line break.</summary>
    [Pure]
    public static DiscordMessageBuilder RewardDm(string guildName, Option<string> guildIcon, string roleName,
        RewardMessage message) =>
        new DiscordMessageBuilder().AddEmbed(new DiscordEmbedBuilder()
            .WithAuthor($"Congratulations on earning {roleName}!", iconUrl: guildIcon.Match(url => url, () => (string?)null))
            .WithFooter($"Message from the moderators of {guildName}.")
            .WithDescription(message.Value.Replace("\\n", "\n", StringComparison.Ordinal)));

    /// <summary>One line per reward, by level, with the role as a mention.</summary>
    [Pure]
    public static Seq<string> RewardLines(LevelRewards rewards) =>
        toSeq(rewards.Entries.OrderBy(reward => reward.RewardLevel).ThenBy(reward => reward.RoleId.Value)
            .Select(reward => $"Level:{reward.RewardLevel} Role:{RoleExtensions.Mention(reward.RoleId)}"
                              + (reward.RewardMessage is { } message ? $" Reward Message: {message.Value}" : "")
                              + "\n"));

    public const string SettingsTitle = "Current Level System Settings";

    /// <summary><c>/LevelSettings View</c>: whether the module is on, each setting by what it does, and both logs.</summary>
    [Pure]
    public static Reply Settings(bool enabled, LevelingSettingEntry settings, LogLine levelUp, LogLine rewards) =>
        Reply.Of(GrimoireColor.DarkPurple,
            $"**Module Enabled:** {enabled}\n"
            + $"**XP per message:** {settings.Amount}\n"
            + $"**XP cooldown:** {Minutes(settings.XpTimeoutPeriod)}\n"
            + $"**Level base:** {settings.Base}\n"
            + $"**Level modifier:** {settings.Modifier}\n"
            + $"**Level-up log:** {LogText(levelUp)}\n"
            + $"**Reward log:** {LogText(rewards)}",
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
        LevelSettingChange.Modifier modifier => ("the level modifier", modifier.Value.ToString()),
        _ => throw new InvariantViolationException($"Unknown level setting change {change}.")
    };

    [Pure]
    private static string Minutes(XpTimeoutPeriod period)
    {
        var minutes = period.Value.TotalMinutes;
        return $"{minutes.ToString("0.##", CultureInfo.InvariantCulture)} minute{(minutes == 1 ? "" : "s")}";
    }

    [Pure]
    private static string LogText(LogLine line) => line switch
    {
        LogLine.Found found => MentionText.Of(found.Channel),
        LogLine.Deleted deleted => $"deleted channel (`{deleted.Channel.Value}`)",
        _ => "Off"
    };

    [Pure]
    private static string Capitalized(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    public const string IgnoresTitle = "Ignored Channels Roles and Users.";
    public const string NoIgnores = "This server does not have any ignored channels, roles or users.";

    /// <summary>
    ///     <c>/Ignore Add</c> and <c>Remove</c>'s reply. Saved: green, the changed targets, then on a second line those
    ///     already so; posted to the mod log with who changed them. Unchanged: yellow, every target already so.
    /// </summary>
    [Pure]
    public static Reply IgnoresChanged(ModeratorCall call, IgnoreDirection direction, Seq<XpTarget> targets,
        Write<IReadOnlySet<XpTarget>> write, Option<GuildLayout> layout)
    {
        var (done, already) = direction is IgnoreDirection.Ignore
            ? ("are now ignored for XP gain.", "were already ignored.")
            : ("are no longer ignored for XP gain.", "weren't ignored.");
        return write.Match(
            changed =>
            {
                var message = $"{IgnoreList(targets.Filter(changed.Contains), layout)} {done}";
                var rest = targets.Filter(target => !changed.Contains(target));
                return Reply.Of(GrimoireColor.Green,
                        rest.IsEmpty ? message : $"{message}\n{IgnoreList(rest, layout)} {already}")
                    .Logged(GuildLogMessage.Text(call.Guild, GuildLogType.Moderation, call.At,
                        $"{MentionText.Of(call.Acting.Moderator)}: {message}", GrimoireColor.DarkPurple));
            },
            () => Reply.Of(GrimoireColor.Yellow, $"{IgnoreList(targets, layout)} {already}"));
    }

    /// <summary>The targets' mentions; a category says it covers every channel in it.</summary>
    [Pure]
    public static string IgnoreList(Seq<XpTarget> targets, Option<GuildLayout> layout) =>
        string.Join(' ', targets.Map(target => target switch
        {
            XpTarget.Channel channel => IsCategory(channel.Id, layout)
                ? $"{MentionText.Of(channel.Id)} (and every channel in it)"
                : MentionText.Of(channel.Id),
            XpTarget.Role role => RoleExtensions.Mention(role.Id),
            XpTarget.Member member => MentionText.Of(member.Id),
            _ => throw new InvariantViolationException($"Unknown XP target {target}.")
        }));

    [Pure]
    private static bool IsCategory(ChannelId channel, Option<GuildLayout> layout) =>
        layout.Bind(found => found.Channel(channel))
            .Exists(found => found.Channel.Type is DiscordChannelType.Category);

    /// <summary><c>/Ignore View</c>: a section each for channels, roles and users, by id, leaving out empty ones.</summary>
    [Pure]
    public static Reply Ignores(XpExclusions exclusions)
    {
        var sections = Seq(
                Section("Channels", exclusions.Channels.OrderBy(id => id.Value), id => MentionText.Of(id)),
                Section("Roles", exclusions.Roles.OrderBy(id => id.Value), RoleExtensions.Mention),
                Section("Users", exclusions.Members.OrderBy(id => id.Value), id => MentionText.Of(id)))
            .Filter(section => !section.IsEmpty);
        return sections.IsEmpty
            ? Reply.Of(GrimoireColor.DarkPurple, NoIgnores, IgnoresTitle)
            : Reply.Pages(GrimoireColor.DarkPurple, IgnoresTitle,
                TextPages.Of(toSeq(sections.SelectMany(section => section.Append("\n")).ToArray()))
                    .Map(page => page.TrimEnd('\n')));
    }

    [Pure]
    private static Seq<string> Section<T>(string heading, IEnumerable<T> ids, Func<T, string> mention)
    {
        var lines = toSeq(ids.Select(id => mention(id) + "\n").ToArray());
        return lines.IsEmpty ? [] : toSeq(lines.Prepend($"**{heading}**\n").ToArray());
    }
}
