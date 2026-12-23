// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared;
using Grimoire.Features.Shared.GuildLog;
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

    /// <summary>How much of a saved command's text the mod log shows.</summary>
    public const int LoggedTextLength = 300;

    public const string NoneUsedYet = "No commands have been used yet.";

    /// <summary>A command's stored embed colour as Discord's.</summary>
    [Pure]
    public static DiscordColor Colour(CustomCommandEmbedColor color) => new(color.Value);

    [Pure]
    public static string NotFound(CustomCommandName name) => $"No command named `{name}` exists.";

    [Pure]
    public static string BuiltIn(CustomCommandName name) =>
        $"`{name}` is the name of one of Grimoire's own commands, so a custom command can't use it.";

    /// <summary>
    ///     The mod-log line for a save from the editor, naming the moderator and the bot, with the start of the text.
    /// </summary>
    [Pure]
    public static GuildLogMessage Saved(ModeratorCall call, LearnedCommand command, bool existed)
    {
        var bot = MentionText.Of(call.Acting.Bot.User.Id);
        var moderator = MentionText.Of(call.Acting.Moderator);
        return GuildLogMessage.Text(call.Guild, GuildLogType.Moderation, call.At,
            (existed
                ? $"{moderator} asked {bot} to update the command: {command.Name}"
                : $"{moderator} asked {bot} to learn a new command: {command.Name}")
            + $"\n{Quoted(command.Content.Value)}",
            GrimoireColor.Purple);
    }

    /// <summary>The mod-log line for a restore from the version picker.</summary>
    [Pure]
    public static GuildLogMessage Restored(ModeratorCall call, CustomCommandName name, DateTimeOffset version) =>
        GuildLogMessage.Text(call.Guild, GuildLogType.Moderation, call.At,
            $"{MentionText.Of(call.Acting.Moderator)} reverted command `{name}` to the version from "
            + $"<t:{version.ToUnixTimeSeconds()}:f>.",
            GrimoireColor.Purple);

    /// <summary>The text cut to <see cref="LoggedTextLength" />, in a code block that it can't close.</summary>
    private static string Quoted(string text) =>
        $"```\n{CommandMessage.Truncate(text.Replace("```", "`\u200b``", StringComparison.Ordinal), LoggedTextLength)}\n```";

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
        Seq<CustomCommandSql.RankingRow> top, Option<Popularity> popularity) =>
        new DiscordEmbedBuilder()
            .WithAuthor($"Stats for !{name}")
            .WithColor(GrimoireColor.Purple)
            .AddField("Total Uses", $"{stats.Total}", true)
            .AddField("Last 30 Days", $"{stats.LastMonth}", true)
            .AddField("Last Year", $"{stats.LastYear}", true)
            .AddField("Last Used", stats.LastUsed is { } lastUsed ? $"<t:{lastUsed.ToUnixTimeSeconds()}:R>" : "Never",
                true)
            .AddField("Popularity", popularity.Match(place => place.Text, () => "Not ranked until used"), true)
            .AddField("Top Users", top.IsEmpty ? "No usage data yet." : Lines(top))
            .Build();

    /// <summary>
    ///     The most used of the <paramref name="ranked" /> commands, at most <see cref="LeaderboardSize" />, with the
    ///     count and uses of all of them in the footer; None when none was used.
    /// </summary>
    [Pure]
    public static Option<DiscordEmbed> Overall(Seq<CustomCommandSql.OverallRow> ranked) =>
        ranked.IsEmpty
            ? None
            : Some(Board("Command Leaderboard",
                string.Join("\n", ranked.Take(LeaderboardSize)
                    .Select((row, index) => $"**{index + 1}.** `!{row.Name}` — {row.Uses} uses")),
                $"{ranked.Count} commands, {ranked.Sum(row => row.Uses)} uses"));

    /// <summary>
    ///     The command's top members, with its uses and its place among the server's commands in the footer, or None
    ///     when it hasn't been used.
    /// </summary>
    [Pure]
    public static Option<DiscordEmbed> Ranking(CustomCommandName name, Seq<CustomCommandSql.RankingRow> rows,
        Option<Popularity> popularity) =>
        rows.Head.Map(first => Board($"Leaderboard for !{name}", Lines(rows),
            $"{first.AllUses} total uses" + popularity.Match(place => $" · {place.Text}", () => string.Empty)));

    [Pure]
    public static string NotUsedYet(CustomCommandName name) => $"Command `!{name}` has not been used yet.";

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
