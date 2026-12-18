// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared;
using Grimoire.Features.Shared.Channels.GuildLog;
using Grimoire.Features.Shared.MemberNames;
using Grimoire.Functional.Boundary;
using Grimoire.Settings.Enums;
using LanguageExt;

namespace Grimoire.Features.CustomCommands;

/// <summary>The custom commands' wording: replies and mod-log lines. Pure.</summary>
public static class CustomCommandEmbeds
{
    public const int LeaderboardSize = 15;
    public const int TopUsers = 3;

    [Pure]
    public static string NotFound(CustomCommandName name) => $"No command named `{name}` exists.";

    [Pure]
    public static string BuiltIn(CustomCommandName name) =>
        $"`{name}` is the name of one of Grimoire's own commands, so a custom command can't use it.";

    /// <summary>"Added" or "Updated", and the mod-log line, which names the moderator and the bot.</summary>
    [Pure]
    public static Reply Learned(ModeratorCall call, CustomCommandName name, bool existed)
    {
        var bot = MentionText.Of(call.Acting.Bot.User.Id);
        var moderator = MentionText.Of(call.Acting.Moderator);
        return Reply.Of(GrimoireColor.Green, existed ? $"Updated {name} custom command." : $"Added {name} custom command.")
            .Logged(GuildLogMessage.Text(call.Guild, GuildLogType.Moderation, call.At,
                existed
                    ? $"{moderator} asked {bot} to update the command: {name}"
                    : $"{moderator} asked {bot} to learn a new command: {name}",
                GrimoireColor.Purple));
    }

    [Pure]
    public static Reply AlreadyForgotten(CustomCommandName name) =>
        Reply.Of(GrimoireColor.Green, $"Command `{name}` was already forgotten.");

    [Pure]
    public static Reply Forgotten(ModeratorCall call, CustomCommandName name) =>
        Reply.Of(GrimoireColor.Green, $"Removed command {name}")
            .Logged(GuildLogMessage.Text(call.Guild, GuildLogType.Moderation, call.At,
                $"{MentionText.Of(call.Acting.Moderator)} asked {MentionText.Of(call.Acting.Bot.User.Id)} to forget "
                + $"command `{name}`.", GrimoireColor.Purple));

    /// <summary>The command's uses and its top members, each named by <see cref="MemberName.Of" />.</summary>
    [Pure]
    public static DiscordEmbed Stats(CustomCommandName name, CustomCommandSql.StatsRow stats,
        Seq<CustomCommandSql.RankingRow> top) =>
        new DiscordEmbedBuilder()
            .WithAuthor($"Stats for !{name}")
            .WithColor(GrimoireColor.Purple)
            .AddField("Total Uses", $"{stats.Total}", true)
            .AddField("Last 30 Days", $"{stats.LastMonth}", true)
            .AddField("Last Year", $"{stats.LastYear}", true)
            .AddField("Last Used", stats.LastUsed is { } lastUsed ? $"<t:{lastUsed.ToUnixTimeSeconds()}:R>" : "Never",
                true)
            .AddField("Top Users", top.IsEmpty ? "No usage data yet." : Lines(top))
            .Build();

    /// <summary>
    ///     The most used of the commands <paramref name="visible" /> keeps, at most <see cref="LeaderboardSize" />,
    ///     with the count and uses of all of them in the footer; None when none was used.
    /// </summary>
    [Pure]
    public static Option<DiscordEmbed> Overall(Seq<CustomCommandSql.OverallRow> rows,
        Func<CustomCommandName, bool> visible)
    {
        var shown = toSeq(rows.AsEnumerable().Where(row => visible(row.Name))
            .OrderByDescending(row => row.Uses).ThenBy(row => row.Name.Value, StringComparer.Ordinal));
        return shown.IsEmpty
            ? None
            : Some(Board("Command Leaderboard",
                string.Join("\n", shown.Take(LeaderboardSize)
                    .Select((row, index) => $"**{index + 1}.** `!{row.Name}` — {row.Uses} uses")),
                $"{shown.Count} commands, {shown.Sum(row => row.Uses)} uses"));
    }

    /// <summary>The command's top members, or None when it hasn't been used.</summary>
    [Pure]
    public static Option<DiscordEmbed> Ranking(CustomCommandName name, Seq<CustomCommandSql.RankingRow> rows) =>
        rows.Head.Map(first => Board($"Leaderboard for !{name}", Lines(rows), $"{first.AllUses} total uses"));

    [Pure]
    public static string NotUsedYet(CustomCommandName name) => $"Command `!{name}` has not been used yet.";

    public const string NoneUsedYet = "No commands have been used yet.";

    private static DiscordEmbed Board(string title, string lines, string footer) =>
        new DiscordEmbedBuilder()
            .WithColor(GrimoireColor.Purple)
            .WithAuthor(title)
            .WithDescription(lines)
            .WithFooter(footer)
            .Build();

    private static string Lines(Seq<CustomCommandSql.RankingRow> rows) =>
        string.Join("\n", rows.Select((row, index) =>
            $"**{index + 1}.** {MemberName.Of(Optional(row.DisplayName), Optional(row.Username), row.User).Text} "
            + $"— {row.Uses} uses"));
}
