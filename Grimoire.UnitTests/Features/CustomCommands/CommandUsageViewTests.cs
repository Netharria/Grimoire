// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using DSharpPlus.Entities;
using Grimoire.Features.CustomCommands;
using Grimoire.Features.CustomCommands.Leaderboard;
using Grimoire.Features.CustomCommands.Stats;
using LanguageExt;
using static Grimoire.UnitTests.Features.CustomCommands.CustomCommandFixture;

namespace Grimoire.UnitTests.Features.CustomCommands;

/// <summary>The stats and leaderboard embeds, and the lines they share.</summary>
public sealed class CommandUsageViewTests
{
    private static readonly DateTimeOffset _lastUsed = new(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);

    private static Seq<CustomCommandSql.RankingRow> Top =>
        [new(new UserId(5), 9, 20, "Ana", "anab"), new(new UserId(6), 4, 20, null, "cole")];

    [Fact]
    public void Lines_number_each_member_from_one_with_their_uses() =>
        CustomCommandEmbeds.Lines(Top).ShouldBe("**1.** Ana (anab) — 9 uses\n**2.** cole — 4 uses");

    [Fact]
    public void Not_found_names_the_command() =>
        CustomCommandEmbeds.NotFound(Name("hello")).ShouldBe("No command named `hello` exists.");

    [Fact]
    public void Stats_show_each_count_inline_with_the_last_use_and_place()
    {
        var embed = ShowStats.Stats(
            Name("hello"),
            new CustomCommandSql.StatsRow(20, 5, 12, _lastUsed),
            Top,
            Some(new Popularity(3, 12))
        );

        embed.Author!.Name.ShouldBe("Stats for !hello");
        Fields(embed)
            .ShouldBe([
                ("Total Uses", "20", true),
                ("Last 30 Days", "5", true),
                ("Last Year", "12", true),
                ("Last Used", $"<t:{_lastUsed.ToUnixTimeSeconds()}:R>", true),
                ("Popularity", "#3 of 12 commands", true),
                ("Top Users", CustomCommandEmbeds.Lines(Top), false),
            ]);
    }

    [Fact]
    public void Stats_of_an_unused_command_say_never_unranked_and_no_data()
    {
        var embed = ShowStats.Stats(
            Name("hello"),
            new CustomCommandSql.StatsRow(0, 0, 0, null),
            [],
            None
        );

        Fields(embed)
            .Skip(3)
            .ShouldBe([
                ("Last Used", "Never", true),
                ("Popularity", "Not ranked until used", true),
                ("Top Users", "No usage data yet.", false),
            ]);
    }

    [Fact]
    public void The_overall_board_lists_the_top_commands_with_every_command_counted_below()
    {
        Seq<CustomCommandSql.OverallRow> ranked = toSeq(
            Enumerable
                .Range(1, ShowCommandLeaderboard.LeaderboardSize + 2)
                .Select(rank => new CustomCommandSql.OverallRow(Name($"c{rank}"), 100 - rank))
        );

        var board = ShowCommandLeaderboard.Overall(ranked).ShouldBeSome();

        board.Author!.Name.ShouldBe("Command Leaderboard");
        var lines = board.Description!.Split('\n');
        lines.Length.ShouldBe(ShowCommandLeaderboard.LeaderboardSize);
        lines[0].ShouldBe("**1.** `!c1` — 99 uses");
        lines[1].ShouldBe("**2.** `!c2` — 98 uses");
        board.Footer!.Text.ShouldBe($"17 commands, {ranked.Sum(row => row.Uses)} uses");
    }

    [Fact]
    public void No_commands_used_is_no_overall_board() =>
        ShowCommandLeaderboard.Overall([]).IsNone.ShouldBeTrue();

    [Fact]
    public void A_command_s_board_lists_its_members_with_its_total_and_place()
    {
        var board = ShowCommandLeaderboard
            .Ranking(Name("hello"), Top, Some(new Popularity(3, 12)))
            .ShouldBeSome();

        board.Author!.Name.ShouldBe("Leaderboard for !hello");
        board.Description.ShouldBe(CustomCommandEmbeds.Lines(Top));
        board.Footer!.Text.ShouldBe("20 total uses · #3 of 12 commands");
    }

    [Fact]
    public void An_unranked_command_s_board_shows_only_its_total() =>
        ShowCommandLeaderboard
            .Ranking(Name("hello"), Top, None)
            .ShouldBeSome()
            .Footer!.Text.ShouldBe("20 total uses");

    [Fact]
    public void An_unused_command_has_no_board_and_says_so()
    {
        ShowCommandLeaderboard.Ranking(Name("hello"), [], None).IsNone.ShouldBeTrue();
        ShowCommandLeaderboard
            .NotUsedYet(Name("hello"))
            .ShouldBe("Command `!hello` has not been used yet.");
    }

    private static Seq<(string Name, string Value, bool Inline)> Fields(DiscordEmbed embed) =>
        toSeq(embed.Fields!.Select(field => (field.Name!, field.Value!, field.Inline)));
}
