// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Logging.MessageLogging;
using Grimoire.Structs;
using static Grimoire.UnitTests.Features.Logging.MessageLogging.MessageLogFixture;
using static Grimoire.UnitTests.Features.Logging.MessageLogging.ReactionFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Logging.MessageLogging;

public sealed class ReactionEmbedsTests
{
    private const ulong Snowflake = 100_000_000_000_000_000;

    private static readonly DeletedMessage _theDelete = new(
        Guild,
        Channel,
        "general",
        TheMessage,
        Created,
        None,
        BotId
    );

    private static readonly ReactionLines _threeAndTwo = new(
        [
            new PresentReaction(ThumbsUp, [Member(1), Member(2), Member(3)]),
            new PresentReaction(Skull, [Member(4), Member(5)]),
        ],
        []
    );

    private static RemovedReaction Removal(ulong user = 7) => new(Key(user, Party), "general");

    private static StoredReactor Reactor(
        string? name = "eve",
        string? avatar = "https://cdn.example/eve.png"
    ) =>
        new(
            Optional(name).Map(value => Username.FromDiscord(value)),
            Optional(avatar).Map(value => AvatarUrl.FromDiscord(value))
        );

    private static string Field(DiscordEmbedBuilder embed, string name) =>
        embed.Fields.Single(field => field.Name == name).Value!;

    [Fact]
    public void TheDeleteLog_ListsPresentReactionsByEmoji_ThenTheRemovedOnes()
    {
        var lines = ReactionLines.Of([
            Reacted(1, Skull, 1),
            Reacted(2, Skull, 2),
            Reacted(3, ThumbsUp, 3),
            Reacted(5, Party, 4, 2),
        ]);

        var embed = MessageLogEmbeds.Deleted(
            Stored(),
            _theDelete,
            new Deleter.Unknown(),
            BotId,
            At,
            lines
        );

        Field(embed, "Reactions")
            .ShouldBe("💀 2: <@1> <@2>\n👍 1: <@3>\nRemoved: <:party:301> <@5> (up 2 s)");
        embed.Fields[^1].Name.ShouldBe("Reactions");
    }

    [Fact]
    public void ADeleteWithoutReactions_HasNoReactionsField() =>
        MessageLogEmbeds
            .Deleted(Stored(), _theDelete, new Deleter.Unknown(), BotId, At, ReactionLines.Empty)
            .Fields.ShouldNotContain(field => field.Name == "Reactions");

    [Fact]
    public void ALongLine_EndsWithHowManyMore_AndKeepsItsCount()
    {
        var lines = ReactionLines.Of(
            toSeq(
                Enumerable
                    .Range(1, 60)
                    .Select(user => Reacted(Snowflake + (ulong)user, Skull, user))
            )
        );

        var text = MessageLogEmbeds.Reactions(lines, 1024).ShouldBeSome();

        text.Length.ShouldBeLessThanOrEqualTo(1024);
        text.ShouldStartWith($"💀 60: <@{Snowflake + 1}> <@{Snowflake + 2}>");
        text.ShouldMatch(@" \+\d+ more$");
    }

    [Fact]
    public void LaterLines_KeepRoomForTheirCounts()
    {
        var lines = ReactionLines.Of(
            toSeq(
                    Enumerable
                        .Range(1, 60)
                        .Select(user => Reacted(Snowflake + (ulong)user, Skull, user))
                )
                .Add(Reacted(9, ThumbsUp, 100))
                .Add(Reacted(8, Party, 0, 3))
        );

        var text = MessageLogEmbeds.Reactions(lines, 120).ShouldBeSome();

        text.Length.ShouldBeLessThanOrEqualTo(120);
        var parts = text.Split('\n');
        parts.Length.ShouldBe(3);
        parts[0].ShouldStartWith("💀 60:");
        parts[0].ShouldEndWith("more");
        parts[1].ShouldStartWith("👍 1:");
        parts[2].ShouldStartWith("Removed:");
    }

    [Fact]
    public void WithoutRoomForTheCounts_ThereIsNoField() =>
        MessageLogEmbeds
            .Reactions(ReactionLines.Of([Reacted(1, Skull, 1)]), 5)
            .IsNone.ShouldBeTrue();

    [Fact]
    public void TheReactionsField_StaysUnderTheEmbedLimit_BesideALongMessage()
    {
        var lines = ReactionLines.Of(
            toSeq(
                Enumerable
                    .Range(1, 60)
                    .Select(user => Reacted(Snowflake + (ulong)user, Skull, user))
            )
        );

        var embed = MessageLogEmbeds.Deleted(
            Stored(new string('x', 4000)),
            _theDelete,
            new Deleter.Unknown(),
            BotId,
            At,
            lines,
            900
        );

        (MessageLogEmbeds.TextLength(embed) + 900).ShouldBeLessThanOrEqualTo(
            MessageLogEmbeds.EmbedTextLimit
        );
        Field(embed, "Reactions").ShouldStartWith("💀 60:");
    }

    [Theory]
    [InlineData(0, "0 s")]
    [InlineData(59, "59 s")]
    [InlineData(60, "1 min")]
    [InlineData(3599, "59 min")]
    [InlineData(3600, "1 h")]
    [InlineData(86399, "23 h")]
    [InlineData(86400, "1 d")]
    [InlineData(172800, "2 d")]
    public void UpTimes_AreOneUnit_RoundedDown(int seconds, string expected) =>
        MessageLogEmbeds.UpTime(TimeSpan.FromSeconds(seconds)).ShouldBe(expected);

    [Fact]
    public void TheRemovalLog_NamesTheReactorTheEmojiAndTheAuthor_WithoutSayingWhoRemovedIt()
    {
        var embed = RemoveReaction.QuickRemoval(
            Removal(),
            TimeSpan.FromSeconds(2),
            Stored("honestly fine"),
            Reactor(),
            At
        );

        embed.Author!.Name.ShouldBe("eve — Reaction removed in #general");
        embed.Author!.IconUrl.ShouldBe("https://cdn.example/eve.png");
        embed.Description.ShouldBe(
            $"Reaction by <@7>: <:party:301> on a message by <@{Author}>, removed 2 s after it was added.\n"
                + $"**[Jump to message](https://discord.com/channels/{Guild}/{Channel}/{TheMessage})**"
        );
        Field(embed, "Message").ShouldBe("```\nhonestly fine\n```");
        embed.Footer!.Text.ShouldBe("User ID: 7");
        embed.Color!.Value.Value.ShouldBe(GrimoireColor.Orange.Value);
    }

    [Fact]
    public void TheRemovalLog_NamesTheMemberBehindAProxy() =>
        RemoveReaction
            .QuickRemoval(Removal(), TimeSpan.FromSeconds(2), Stored(proxy: Proxy), Reactor(), At)
            .Description!.ShouldContain($"on a message by <@{Original}>");

    [Fact]
    public void TheRemovalLog_OfAPurgedMessage_SaysSo_WithoutAMessageField()
    {
        var embed = RemoveReaction.QuickRemoval(
            Removal(),
            TimeSpan.FromSeconds(2),
            None,
            Reactor(),
            At
        );

        embed.Description!.ShouldContain("on a message no longer in the log,");
        embed.Fields.ShouldBeEmpty();
    }

    [Fact]
    public void TheRemovalLog_OfAMessageWithoutText_SaysNoText() =>
        Field(
                RemoveReaction.QuickRemoval(
                    Removal(),
                    TimeSpan.FromSeconds(2),
                    Stored(" "),
                    Reactor(),
                    At
                ),
                "Message"
            )
            .ShouldBe(MessageLogEmbeds.NoText);

    [Fact]
    public void TheRemovalLog_WithNoStoredProfile_HasOnlyTheTitle()
    {
        var embed = RemoveReaction.QuickRemoval(
            Removal(),
            TimeSpan.FromSeconds(2),
            Stored(),
            Reactor(null, null),
            At
        );

        embed.Author!.Name.ShouldBe("Reaction removed in #general");
        embed.Author!.IconUrl.ShouldBeNull();
    }

    [Fact]
    public void APreview_IsCutAtAWord()
    {
        var text = string.Join(' ', Enumerable.Repeat("word", 60));

        var preview = RemoveReaction.Preview(text);

        preview.ShouldEndWith("word…");
        preview.Length.ShouldBeLessThanOrEqualTo(RemoveReaction.PreviewLength + 1);
    }

    [Fact]
    public void APreview_WithoutSpaces_IsCutAtTheLength() =>
        RemoveReaction.Preview(new string('x', 300)).ShouldBe(new string('x', 200) + "…");

    [Fact]
    public void AShortText_IsShownWhole() => RemoveReaction.Preview("short").ShouldBe("short");

    [Fact]
    public void TheBulkDump_ListsEachMessagesReactions_ByName()
    {
        var other = new MessageId(901);
        var dump = BulkDump.Markdown(
            [Stored("a"), Stored("b", id: other)],
            reactions:
            [
                Reacted(1, Skull, 1, username: "ana"),
                Reacted(2, Skull, 2),
                Reacted(3, Party, 3, 2, "e_ve"),
            ]
        );

        dump.ShouldContain("Reactions: 💀 2 (ana, 2)\nRemoved: :party: e\\_ve (up 2 s)\n");
        dump[dump.IndexOf($"message `{other}`", StringComparison.Ordinal)..]
            .ShouldNotContain("Reactions:");
    }

    private static ReactingMember Member(ulong id) => new(new UserId(id), None);

    [Theory]
    [InlineData(20, "👍 3: <@1> <@2> <@3>")]
    [InlineData(19, "👍 3: <@1> +2 more")]
    [InlineData(17, "👍 3: +3 more")]
    [InlineData(13, "👍 3: +3 more")]
    public void OneLine_TakesTheMostMembersThatFit(int room, string expected) =>
        MessageLogEmbeds
            .Reactions(_threeAndTwo with { Present = _threeAndTwo.Present.Take(1) }, room)
            .ShouldBe(Some(expected));

    [Fact]
    public void OneLine_WithoutRoomForItsCount_IsNone() =>
        MessageLogEmbeds
            .Reactions(_threeAndTwo with { Present = _threeAndTwo.Present.Take(1) }, 12)
            .ShouldBe(None);

    [Theory]
    [InlineData(36, "👍 3: <@1> <@2> <@3>\n💀 2: <@4> <@5>")]
    [InlineData(35, "👍 3: <@1> <@2> <@3>\n💀 2: +2 more")]
    [InlineData(34, "👍 3: <@1> <@2> <@3>\n💀 2: +2 more")]
    [InlineData(33, "👍 3: <@1> +2 more\n💀 2: +2 more")]
    [InlineData(27, "👍 3: +3 more\n💀 2: +2 more")]
    public void TwoLines_ShareTheRoom_KeepingTheSecondsCount(int room, string expected) =>
        MessageLogEmbeds.Reactions(_threeAndTwo, room).ShouldBe(Some(expected));

    [Theory]
    [InlineData(62, "👍 3: <@1> <@2> <@3>\n💀 2: <@4> <@5>\nRemoved: 👍 <@9> (up 2 s)")]
    [InlineData(61, "👍 3: <@1> <@2> <@3>\n💀 2: <@4> <@5>\nRemoved: +1 more")]
    public void ALaterLine_GetsWhatTheEarlierLinesLeft(int room, string expected) =>
        MessageLogEmbeds
            .Reactions(
                _threeAndTwo with
                {
                    Removed =
                    [
                        new RemovedReactionLine(ThumbsUp, Member(9), TimeSpan.FromSeconds(2)),
                    ],
                },
                room
            )
            .ShouldBe(Some(expected));

    [Fact]
    public void TwoLines_WithoutRoomForBothCounts_AreNone() =>
        MessageLogEmbeds.Reactions(_threeAndTwo, 26).ShouldBe(None);

    [Fact]
    public void RemovedReactions_AreOneLine_SeparatedByCommas() =>
        MessageLogEmbeds
            .Reactions(
                new ReactionLines(
                    [],
                    [
                        new RemovedReactionLine(ThumbsUp, Member(1), TimeSpan.FromSeconds(2)),
                        new RemovedReactionLine(Skull, Member(2), TimeSpan.FromMinutes(5)),
                    ]
                ),
                1024
            )
            .ShouldBe(Some("Removed: 👍 <@1> (up 2 s), 💀 <@2> (up 5 min)"));

    [Fact]
    public void TextLength_CountsEveryPartDiscordCounts()
    {
        var embed = new DiscordEmbedBuilder()
            .WithTitle("ab")
            .WithDescription("cde")
            .WithAuthor("f")
            .WithFooter("gh")
            .AddField("i", "jk")
            .AddField("l", "m");

        MessageLogEmbeds.TextLength(embed).ShouldBe(13);
    }

    [Fact]
    public void APreviewOfExactlyTheLength_IsWhole() =>
        RemoveReaction.Preview(new string('x', 200)).ShouldBe(new string('x', 200));

    [Fact]
    public void APreview_CutsAtTheLastSpaceBeforeTheLength() =>
        RemoveReaction
            .Preview(new string('a', 120) + " " + new string('b', 79) + " " + new string('c', 50))
            .ShouldBe(new string('a', 120) + "…");

    [Fact]
    public void APreview_CutsAtASpaceHalfwayIn() =>
        RemoveReaction
            .Preview(new string('a', 100) + " " + new string('b', 150))
            .ShouldBe(new string('a', 100) + "…");

    [Fact]
    public void TheBulkDump_SeparatesEmojiAndRemovals()
    {
        var dump = BulkDump.Markdown(
            [Stored("a")],
            reactions:
            [
                Reacted(1, Skull, 1, username: "ana"),
                Reacted(2, ThumbsUp, 2, username: "bo"),
                Reacted(3, Party, 3, 2, "cy"),
                Reacted(4, Skull, 4, 3, "di"),
            ]
        );

        dump.ShouldContain("Reactions: 💀 1 (ana) · 👍 1 (bo)\n");
        dump.ShouldContain("Removed: :party: cy (up 2 s), 💀 di (up 3 s)\n");
    }
}
