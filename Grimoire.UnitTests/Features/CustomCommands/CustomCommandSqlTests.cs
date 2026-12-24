// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using Grimoire.Features.CustomCommands;
using Grimoire.Functional.Data;
using Grimoire.UnitTests.Features.Moderation;
using LanguageExt;
using static Grimoire.UnitTests.Features.CustomCommands.CustomCommandFixture;

namespace Grimoire.UnitTests.Features.CustomCommands;

/// <summary>The custom command statements' parameters, and the rows they read.</summary>
public sealed class CustomCommandSqlTests
{
    private static object? Value(Sql sql, string name) =>
        ModerationFixture.Value(sql.Parameters!, name);

    [Fact]
    public void A_save_stores_the_command_s_format()
    {
        Value(CustomCommandSql.Save(Guild, Plain("hello", "Hi"), new SaveBasis.Any()), "Type")
            .ShouldBe("Text");
        Value(CustomCommandSql.Save(Guild, Embedded("hello", "Hi"), new SaveBasis.Any()), "Type")
            .ShouldBe("Embed");
    }

    [Fact]
    public void Stats_count_the_last_30_and_365_days()
    {
        var sql = CustomCommandSql.Stats(Guild, Name("hello"), Created);

        Value(sql, "Month").ShouldBe(Created.AddDays(-30));
        Value(sql, "Year").ShouldBe(Created.AddDays(-365));
    }

    [Fact]
    public void Compaction_from_the_first_key_starts_below_every_key()
    {
        var sql = CustomCommandSql.CompactionCandidates(Created, None, 100);

        (Value(sql, "AfterName"), Value(sql, "AfterGuild"), Value(sql, "AfterUser")).ShouldBe(
            ("", -1L, -1L)
        );
    }

    [Fact]
    public void Compaction_after_a_key_starts_after_it()
    {
        var sql = CustomCommandSql.CompactionCandidates(
            Created,
            Some(new UsageKey(Guild, Name("hello"), new UserId(7))),
            100
        );

        (Value(sql, "AfterName"), Value(sql, "AfterGuild"), Value(sql, "AfterUser")).ShouldBe(
            ("hello", 1L, 7L)
        );
    }

    [Fact]
    public void The_ranked_lists_name_their_members()
    {
        CustomCommandSql
            .Ranking(Guild, Name("hello"), 3)
            .Text.ShouldContain("h.\"UserId\" = u.\"User\"");
        CustomCommandSql
            .VersionPage(Guild, Name("hello"), None, 3)
            .Text.ShouldContain("h.\"UserId\" = p.\"ModeratorId\"");
    }

    [Fact]
    public void A_text_row_is_plain_text() =>
        Row("Text", null).ToCommand().Format.ShouldBe(CommandFormat.PlainText);

    [Fact]
    public void An_embed_row_keeps_its_colour() =>
        Row("Embed", "#FF0000")
            .ToCommand()
            .Format.ShouldBe(
                new CommandFormat.Embed(
                    Some(CustomCommandEmbedColor.Create("#FF0000").ShouldSucceed())
                )
            );

    [Fact]
    public void An_embed_row_with_a_colour_no_longer_valid_has_the_default_colour() =>
        Row("Embed", "not a colour").ToCommand().Format.ShouldBe(new CommandFormat.Embed(None));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_save_existed_when_there_was_a_newest_version(bool existed) =>
        new CustomCommandSql.Saving(false, existed ? Created : null, 0).Existed.ShouldBe(existed);

    private static CustomCommandSql.CommandRow Row(string type, string? colour) =>
        new()
        {
            Name = Name("hello"),
            CommandType = type,
            Content = CustomCommandContent.Create("Hi", ContentLimit.Plain).ShouldSucceed(),
            EmbedColor = colour,
            CreatedAt = Created,
        };
}
