// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared;
using Grimoire.Features.Shared.GuildLog;
using Grimoire.Functional.Discord;
using Grimoire.Settings.Domain.Values;
using Grimoire.Settings.Enums;
using LanguageExt;

namespace Grimoire.Features.Leveling;

/// <summary>Leveling's posts and DMs: the level-up and reward logs and the reward DM. Pure.</summary>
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
            + string.Join(' ', granted.Map(MentionText.Of)),
            GrimoireColor.DarkPurple, member.User.Username.Value, $"{member.User.Id.Value}");

    /// <summary>The DM sent with a reward that has a message. A typed <c>\n</c> becomes a line break.</summary>
    [Pure]
    public static DiscordMessageBuilder RewardDm(string guildName, Option<string> guildIcon, string roleName,
        RewardMessage message) =>
        new DiscordMessageBuilder().AddEmbed(new DiscordEmbedBuilder()
            .WithAuthor($"Congratulations on earning {roleName}!", iconUrl: guildIcon.Match(url => url, () => (string?)null))
            .WithFooter($"Message from the moderators of {guildName}.")
            .WithDescription(message.Value.Replace("\\n", "\n", StringComparison.Ordinal)));

}
