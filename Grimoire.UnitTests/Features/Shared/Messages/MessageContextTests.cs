// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Moderation.SpamFilter;
using Grimoire.Features.Shared.Messages;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Shared.Messages;

/// <summary>What the steps get of a posted message.</summary>
public sealed class MessageContextTests
{
    private static readonly ChannelId _thread = new(21);
    private static readonly ChannelId _channel = new(20);
    private static readonly ChannelId _category = new(19);
    private static readonly MessageId _message = new(30);
    private static readonly UserId _author = new(40);
    private static readonly Poster.Member _member = new(Member(_author, 5), false);

    private static PostedMessage Posted(
        string? content = "hello\nthere",
        bool webhook = false,
        Option<Poster.Member> member = default,
        DiscordMessageType? type = DiscordMessageType.Default
    ) =>
        new(
            Guild,
            "The Guild",
            _thread,
            true,
            [(_thread, _channel), (_channel, _category), (_category, null)],
            _message,
            type,
            At,
            content,
            _author,
            webhook,
            member.IsSome ? member : Some(_member),
            [(1UL, "https://cdn.test/1.png"), (2UL, null), (3UL, " ")],
            2,
            [new UserId(41), new UserId(42)],
            [new RoleId(50)],
            Some(new MessageId(29))
        );

    [Theory]
    [InlineData(10UL, 40UL, false)]
    [InlineData(null, 40UL, true)]
    [InlineData(10UL, 2UL, true)]
    public void ADmOrTheBotsOwnMessage_IsDropped(ulong? guild, ulong author, bool dropped) =>
        MessageSkip.Dropped(guild, author, 2).ShouldBe(dropped);

    [Fact]
    public void AMembersMessage_IsCopied()
    {
        var context = MessageContext.Of(Posted()).ShouldBeSome();

        context.Guild.ShouldBe(Guild);
        context.GuildName.ShouldBe("The Guild");
        context.Channel.ShouldBe(_thread);
        context.InThread.ShouldBeTrue();
        context.Message.ShouldBe(_message);
        context.Kind.ShouldBe(MessageKind.Regular);
        context.Poster.ShouldBe(_member);
    }

    [Fact]
    public void TheChannelTree_MapsEachChannelToItsParent() =>
        MessageContext
            .Of(Posted())
            .ShouldBeSome()
            .Parents.ShouldBe(
                new Dictionary<ChannelId, ChannelId?>
                {
                    [_thread] = _channel,
                    [_channel] = _category,
                    [_category] = null,
                }
            );

    [Fact]
    public void AWebhooksMessage_IsPostedByTheWebhook() =>
        MessageContext
            .Of(Posted(webhook: true))
            .ShouldBeSome()
            .Poster.ShouldBeOfType<Poster.Webhook>();

    [Fact]
    public void AMessageFromNeitherAMemberNorAWebhook_IsDropped() =>
        MessageContext.Of(Posted() with { Member = None }).IsNone.ShouldBeTrue();

    [Theory]
    [InlineData(DiscordMessageType.Default, MessageKind.Regular)]
    [InlineData(DiscordMessageType.Reply, MessageKind.Regular)]
    [InlineData(DiscordMessageType.GuildMemberJoin, MessageKind.Other)]
    [InlineData(null, MessageKind.Other)]
    public void AMessagesKind_IsRegularOnlyForADefaultOrAReply(
        DiscordMessageType? type,
        MessageKind kind
    ) => MessageContext.Of(Posted(type: type)).ShouldBeSome().Kind.ShouldBe(kind);

    [Fact]
    public void TheFacts_DescribeTheMessage() =>
        MessageContext
            .Of(Posted())
            .ShouldBeSome()
            .Facts.ShouldBe(
                new MessageFacts(
                    _message,
                    At,
                    11,
                    "hello\nthere".GetHashCode(StringComparison.Ordinal),
                    1,
                    true,
                    2,
                    3
                )
            );

    [Fact]
    public void AMessageWithoutContentOrAttachments_HasEmptyFacts()
    {
        var facts = MessageContext
            .Of(
                Posted(content: null) with
                {
                    Attachments = [],
                    MentionedUsers = [],
                    MentionedRoles = [],
                }
            )
            .ShouldBeSome()
            .Facts;

        facts.ContentLength.ShouldBe(0);
        facts.LineBreaks.ShouldBe(0);
        facts.HasAttachments.ShouldBeFalse();
        facts.Mentions.ShouldBe(0);
    }

    [Fact]
    public void TheCopy_KeepsTheTextReplyAndAttachmentsWithAUrl()
    {
        var copy = MessageContext.Of(Posted()).ShouldBeSome().Copy;

        copy.Author.ShouldBe(_author);
        copy.CreatedAt.ShouldBe(At);
        copy.Content.ShouldBe("hello\nthere");
        copy.ReplyTo.ShouldBe(Some(new MessageId(29)));
        copy.Attachments.ShouldBe([
            (new AttachmentId(1), AttachmentUrl.FromDiscord("https://cdn.test/1.png")),
        ]);
        copy.Mentions.ShouldBe(
            new MessageMentions([new UserId(41), new UserId(42)], [new RoleId(50)])
        );
    }

    [Fact]
    public void TheCopy_OfAMessageWithoutContent_IsEmpty() =>
        MessageContext.Of(Posted(content: null)).ShouldBeSome().Copy.Content.ShouldBeEmpty();
}
