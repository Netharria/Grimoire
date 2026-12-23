// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text;
using DSharpPlus.Entities;
using Grimoire.Features.Logging.MessageLogging;
using Grimoire.Features.Shared;
using Grimoire.Structs;
using LanguageExt;
using static Grimoire.UnitTests.Features.Logging.MessageLogging.MessageLogFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Logging.MessageLogging;

public sealed class MessageLogEmbedsTests
{
    private static readonly DeletedMessage _deleted = new(
        Guild,
        Channel,
        "general",
        TheMessage,
        Created,
        None,
        BotId
    );
    private static readonly EditedMessage _edit = new(
        Guild,
        Channel,
        "general",
        TheMessage,
        "after",
        At
    );

    private static Seq<(string Name, string Value)> Fields(DiscordEmbedBuilder embed) =>
        toSeq(embed.Fields.Select(field => (field.Name!, field.Value!)));

    [Fact]
    public void ADelete_NamesTheChannelTheAuthorAndTheText()
    {
        var embed = MessageLogEmbeds.Deleted(
            Stored("bye"),
            _deleted,
            new Deleter.Unknown(),
            BotId,
            At
        );

        embed.Author!.Name.ShouldBe("Message deleted in #general");
        Fields(embed)
            .ShouldBe([
                ("Channel", "<#501>"),
                ("Message Id", "900"),
                ("Author", "<@40>"),
                ("**Content**", "bye"),
            ]);
        embed.Color.ShouldBe(GrimoireColor.Red);
        embed.Timestamp.ShouldBe(At);
    }

    [Fact]
    public void TheFieldsBeforeTheText_AreInline_AndTheAvatarIsTheThumbnail()
    {
        var stored = Stored("bye") with { Avatar = "https://cdn.test/avatar.png" };

        var embed = MessageLogEmbeds.Deleted(
            stored,
            _deleted,
            new Deleter.Moderator(Moderator, None),
            BotId,
            At
        );

        embed.Fields.Where(field => field.Name != "**Content**").ShouldAllBe(field => field.Inline);
        embed.Thumbnail!.Url.ShouldBe("https://cdn.test/avatar.png");
    }

    [Fact]
    public void ADeletedProxysFields_AreInline() =>
        MessageLogEmbeds
            .Deleted(Stored(proxy: Proxy), _deleted, new Deleter.Unknown(), BotId, At)
            .Fields.Where(field => field.Name != "**Content**")
            .ShouldAllBe(field => field.Inline);

    [Fact]
    public void ADeleteWithoutText_HasNoContentField() =>
        Fields(MessageLogEmbeds.Deleted(Stored(""), _deleted, new Deleter.Unknown(), BotId, At))
            .Map(field => field.Name)
            .ShouldNotContain("**Content**");

    [Fact]
    public void ADeletedProxy_NamesTheMemberBehindIt()
    {
        var embed = MessageLogEmbeds.Deleted(
            Stored(proxy: Proxy),
            _deleted,
            new Deleter.Unknown(),
            BotId,
            At
        );

        Fields(embed).ShouldContain(("Original Author", "<@41>"));
        Fields(embed).ShouldContain(("System Id", "abcde"));
        Fields(embed).ShouldContain(("Member Id", "fghij"));
        Fields(embed).Map(field => field.Name).ShouldNotContain("Author");
    }

    [Fact]
    public void TheDeleter_IsTheModerator_OrTheBotWithItsReason()
    {
        Fields(
                MessageLogEmbeds.Deleted(
                    Stored(),
                    _deleted,
                    new Deleter.Moderator(Moderator, None),
                    BotId,
                    At
                )
            )
            .ShouldContain(("Deleted By", "<@30>"));
        Fields(
                MessageLogEmbeds.Deleted(
                    Stored(),
                    _deleted,
                    new Deleter.Bot(new BotDeletion.Spam()),
                    BotId,
                    At
                )
            )
            .ShouldContain(("Deleted By", "<@2> (spam)"));
        Fields(
                MessageLogEmbeds.Deleted(
                    Stored(),
                    _deleted,
                    new Deleter.Bot(new BotDeletion.ThreadLocked()),
                    BotId,
                    At
                )
            )
            .ShouldContain(("Deleted By", "<@2> (thread locked)"));
        Fields(
                MessageLogEmbeds.Deleted(
                    Stored(),
                    _deleted,
                    new Deleter.Bot(new BotDeletion.Purged(Moderator)),
                    BotId,
                    At
                )
            )
            .ShouldContain(("Deleted By", "<@2> (purged by <@30>)"));
    }

    [Fact]
    public void AReply_LinksTheMessageItRepliedTo() =>
        MessageLogEmbeds
            .Deleted(Stored(replyTo: new MessageId(5)), _deleted, new Deleter.Unknown(), BotId, At)
            .Description.ShouldBe("**[Reply To](https://discord.com/channels/10/501/5)**");

    [Fact]
    public void AnEdit_ShowsBeforeAndAfterInOneEmbed()
    {
        var embed = MessageLogEmbeds
            .Edited(Stored("before"), _edit, Text("before"), Text("after"))
            .ShouldHaveSingleItem();

        embed.Author!.Name.ShouldBe("Message edited in #general");
        embed.Description.ShouldBe("**[Jump Url](https://discord.com/channels/10/501/900)**");
        Fields(embed).ShouldContain(("Before", "before"));
        Fields(embed).ShouldContain(("After", "after"));
        embed.Color.ShouldBe(GrimoireColor.Yellow);
    }

    [Fact]
    public void ALongEdit_IsSplitInTwo()
    {
        var before = new string('a', 2500);
        var after = new string('b', 2500);

        var embeds = MessageLogEmbeds.Edited(Stored(before), _edit, Text(before), Text(after));

        embeds.Count.ShouldBe(2);
        Fields(embeds[0]).Map(field => field.Name).ShouldNotContain("After");
        Fields(embeds[1]).Map(field => field.Name).ShouldNotContain("Before");
    }

    [Fact]
    public void AnEditToNoText_SaysSo() =>
        Fields(
                MessageLogEmbeds
                    .Edited(Stored("caption"), _edit, Text("caption"), Text(""))
                    .Single()
            )
            .ShouldContain(("After", MessageLogEmbeds.NoText));

    [Fact]
    public void TheBulkEmbed_CountsEveryDelete_AndShowsTheReason()
    {
        var bulk = new BulkDeletedMessages(
            Guild,
            Channel,
            [new MessageId(1), new MessageId(2), new MessageId(3)],
            BotId
        );

        var embed = LogBulkDelete.BulkDeleted(
            bulk,
            2,
            new Deleter.Moderator(BotId, "ModName purged these messages."),
            BotId,
            At
        );

        embed.Title.ShouldBe("Bulk message delete");
        embed.Description.ShouldBe(
            "**Messages deleted:** 3 · **Saved in the log:** 2\n**Channel:** <#501>\n"
                + "**Deleted by:** <@2> — ModName purged these messages.\n"
                + "The saved messages are in the attached file."
        );
    }

    [Fact]
    public void TheBulkEmbed_WithoutADeleter_HasNoDeleterLine() =>
        LogBulkDelete
            .BulkDeleted(
                new BulkDeletedMessages(Guild, Channel, [new MessageId(1)], BotId),
                1,
                new Deleter.Unknown(),
                BotId,
                At
            )
            .Description!.ShouldNotContain("Deleted by");

    [Fact]
    public void TheDumpsName_IsUtcWithoutColons() =>
        LogBulkDelete
            .BulkFileName(new DateTimeOffset(2026, 12, 15, 11, 30, 0, TimeSpan.FromHours(1)))
            .ShouldBe("bulk-delete-20261215-103000.md");
}

public sealed class BulkDumpTests
{
    [Fact]
    public void EachMessage_IsNamed_ThenShownExactlyInACodeBlock() =>
        BulkDump
            .Markdown([
                Stored(
                    "# not a heading\n```code```",
                    username: "mo_d",
                    attachments: ["https://cdn.test/a.png"]
                ),
            ])
            .ShouldBe(
                "# Bulk message delete\n\n1 message\n\n"
                    + "**mo\\_d** (`40`) · message `900`\n\n````\n# not a heading\n```code```\n````\n"
                    + "\nAttachments:\n\n- <https://cdn.test/a.png>\n\n"
            );

    [Fact]
    public void AnAuthorWithoutHistory_IsUnknown() =>
        BulkDump
            .Markdown([
                Stored("hi", username: null),
                Stored("there", username: null, id: new MessageId(901)),
            ])
            .ShouldStartWith("# Bulk message delete\n\n2 messages\n\n**Unknown User** (`40`)");

    [Fact]
    public void AProxy_IsNamedByTheMemberBehindIt() =>
        BulkDump
            .Markdown([Stored("hi", proxy: Proxy, author: new UserId(77), username: "Ann")])
            .ShouldContain(
                "**Ann** (`41`) via PluralKit (system `abcde`, member `fghij`) · message `900`\n"
            );

    [Fact]
    public void AnEditedMessage_ShowsItsLastText_ThenItsEarlierVersionsCollapsed() =>
        BulkDump
            .Markdown([Stored("first", [Edited(1, "second"), Edited(2, "last")])])
            .ShouldEndWith(
                "```\nlast\n```\n\n<details>\n<summary>Edited 2 times: earlier versions</summary>\n\n"
                    + $"{Created.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC (original)\n\n```\nfirst\n```\n\n"
                    + $"{Created.AddMinutes(1).UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC\n\n```\nsecond\n```\n\n"
                    + "</details>\n\n"
            );

    [Fact]
    public void OneEdit_IsOneTime() =>
        BulkDump
            .Markdown([Stored("first", [Edited(1, "last")])])
            .ShouldContain("<summary>Edited 1 time: earlier versions</summary>");

    [Fact]
    public void EachAttachment_IsOneLine() =>
        BulkDump
            .Markdown([
                Stored("hi", attachments: ["https://cdn.test/a.png", "https://cdn.test/b.png"]),
            ])
            .ShouldContain(
                "Attachments:\n\n- <https://cdn.test/a.png>\n- <https://cdn.test/b.png>\n"
            );

    [Fact]
    public void UnderTheLimit_NothingIsLeftOut()
    {
        Seq<StoredMessage> messages = [Stored("first", [Edited(1, "last")])];
        var full = BulkDump.Markdown(messages);

        var exact = BulkDump.Markdown(messages, Encoding.UTF8.GetByteCount(full));

        exact.ShouldBe(full);
        exact.ShouldNotContain("left out");
    }

    [Fact]
    public void TheLongestHistory_ByItsWholeLength_IsLeftOutFirst()
    {
        var manyEdits = Stored(
            new string('m', 2000),
            [Edited(1, new string('n', 2000)), Edited(2, "now")],
            id: new MessageId(1)
        );
        var oneLongEdit = Stored(
            "kept-earlier-" + new string('o', 3000),
            [Edited(1, "then")],
            id: new MessageId(2)
        );
        Seq<StoredMessage> messages = [manyEdits, oneLongEdit];
        var full = BulkDump.Markdown(messages);

        var trimmed = BulkDump.Markdown(messages, Encoding.UTF8.GetByteCount(full) - 3500);

        trimmed.ShouldContain("kept-earlier-");
        trimmed.ShouldNotContain(new string('m', 2000));
    }

    [Fact]
    public void AnUneditedMessage_HasNoSection() =>
        BulkDump.Markdown([Stored("hi")]).ShouldNotContain("<details>");

    [Fact]
    public void AVersionHoldingTheClosingTag_StaysInsideItsBlock() =>
        BulkDump
            .Markdown([Stored("</details> ```", [Edited(1, "now")])])
            .ShouldContain("````\n</details> ```\n````\n");

    [Fact]
    public void OverTheLimit_TheLongestHistoryGoesFirst_AndTheHeadingSaysSo()
    {
        var longHistory = Stored(
            "x",
            [Edited(1, new string('l', 3000)), Edited(2, "now")],
            id: new MessageId(1)
        );
        var shortHistory = Stored("y", [Edited(1, "short")], id: new MessageId(2));
        var full = BulkDump.Markdown([longHistory, shortHistory]);

        var trimmed = BulkDump.Markdown([longHistory, shortHistory], full.Length - 100);

        trimmed.ShouldContain("Some earlier versions of edited messages are left out");
        trimmed.ShouldNotContain(new string('l', 3000));
        trimmed.ShouldContain("```\ny\n```");
    }
}
