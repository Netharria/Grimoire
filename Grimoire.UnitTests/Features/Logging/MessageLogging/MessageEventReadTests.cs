// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.MessageLogging;
using LanguageExt;

namespace Grimoire.UnitTests.Features.Logging.MessageLogging;

/// <summary>Which edits, deletes and reactions the message log takes from the gateway's events.</summary>
public sealed class MessageEventReadTests
{
    private const ulong Guild = 10;
    private const ulong Bot = 2;
    private static readonly ChannelId _channel = new(20);
    private static readonly MessageId _message = new(30);
    private static readonly UserId _author = new(40);
    private static readonly DateTimeOffset _at = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly EditedPlace _editPlace = new(_channel, "general", _message);
    private static readonly DeletedPlace _deletePlace = new(_channel, "general", _message, _at);

    [Fact]
    public void AWebhooksMessage_IsAWebhooks_WhoeverTheAuthor() =>
        CachedAuthor.Of(true, 40, true).ShouldBe(Some(new CachedAuthor.Webhook().As()));

    [Fact]
    public void ABotsMessage_IsABots() =>
        CachedAuthor.Of(false, 40, true).ShouldBe(Some(new CachedAuthor.Bot(_author).As()));

    [Fact]
    public void APersonsMessage_IsAPersons() =>
        CachedAuthor.Of(false, 40, false).ShouldBe(Some(new CachedAuthor.Person(_author).As()));

    [Fact]
    public void AnUncachedAuthor_IsNone() =>
        CachedAuthor.Of(false, null, false).IsNone.ShouldBeTrue();

    [Fact]
    public void AnEdit_IsCopied() =>
        EditedMessage
            .Of(Guild, _editPlace, CachedAuthor.Of(false, 40, false), _at, "before", "after")
            .ShouldBe(
                Some(
                    new EditedMessage(
                        new GuildId(Guild),
                        _channel,
                        "general",
                        _message,
                        "after",
                        _at
                    )
                )
            );

    [Fact]
    public void AnEdit_WithAnUncachedAuthorOrBefore_IsCopied() =>
        EditedMessage.Of(Guild, _editPlace, None, _at, null, "after").IsSome.ShouldBeTrue();

    [Fact]
    public void AWebhooksEdit_IsCopied() =>
        EditedMessage
            .Of(Guild, _editPlace, CachedAuthor.Of(true, Bot, true), _at, "before", "after")
            .IsSome.ShouldBeTrue();

    [Fact]
    public void AnEditInADm_IsDropped() =>
        EditedMessage
            .Of(null, _editPlace, CachedAuthor.Of(false, 40, false), _at, "before", "after")
            .IsNone.ShouldBeTrue();

    [Theory]
    [InlineData(Bot)]
    [InlineData(99UL)]
    public void ABotsEdit_IsDropped(ulong bot) =>
        EditedMessage
            .Of(Guild, _editPlace, CachedAuthor.Of(false, bot, true), _at, "before", "after")
            .IsNone.ShouldBeTrue();

    [Fact]
    public void AnUpdateWithoutAnEditTime_IsDropped() =>
        EditedMessage
            .Of(Guild, _editPlace, CachedAuthor.Of(false, 40, false), null, "before", "after")
            .IsNone.ShouldBeTrue();

    [Fact]
    public void AnEditOfTheSameText_IsDropped() =>
        EditedMessage
            .Of(Guild, _editPlace, CachedAuthor.Of(false, 40, false), _at, "same", "same")
            .IsNone.ShouldBeTrue();

    [Fact]
    public void AnEditDifferingOnlyInCase_IsCopied() =>
        EditedMessage
            .Of(Guild, _editPlace, CachedAuthor.Of(false, 40, false), _at, "Same", "same")
            .IsSome.ShouldBeTrue();

    [Fact]
    public void ADelete_IsCopied_WithItsCachedAuthorAndTheBot()
    {
        var author = CachedAuthor.Of(false, 40, false);

        DeletedMessage
            .Of(Guild, _deletePlace, author, Bot)
            .ShouldBe(
                Some(
                    new DeletedMessage(
                        new GuildId(Guild),
                        _channel,
                        "general",
                        _message,
                        _at,
                        author,
                        new UserId(Bot)
                    )
                )
            );
    }

    [Fact]
    public void ADeleteInADm_IsDropped() =>
        DeletedMessage.Of(null, _deletePlace, None, Bot).IsNone.ShouldBeTrue();

    [Fact]
    public void TheBotsOwnDelete_IsDropped() =>
        DeletedMessage
            .Of(Guild, _deletePlace, CachedAuthor.Of(false, Bot, true), Bot)
            .IsNone.ShouldBeTrue();

    [Fact]
    public void AnotherBotsDelete_IsCopied() =>
        DeletedMessage
            .Of(Guild, _deletePlace, CachedAuthor.Of(false, 99, true), Bot)
            .IsSome.ShouldBeTrue();

    [Fact]
    public void ADeleteWithAnUncachedAuthor_IsCopied() =>
        DeletedMessage.Of(Guild, _deletePlace, None, Bot).IsSome.ShouldBeTrue();

    [Fact]
    public void AnEmojiRemoval_IsCopied() =>
        ClearedReactions
            .OneEmoji(Guild, _message, ReactionEmoji.Of(0, "👍", false))
            .Map(cleared => cleared.Emoji.Map(emoji => emoji.ToString()))
            .ShouldBe(Some(Some("👍")));

    [Fact]
    public void AnEmojiRemovalInADm_IsDropped() =>
        ClearedReactions
            .OneEmoji(null, _message, ReactionEmoji.Of(0, "👍", false))
            .IsNone.ShouldBeTrue();

    [Fact]
    public void AnEmojiRemoval_OfAnEmojiThatCantBeStored_IsDropped() =>
        ClearedReactions
            .OneEmoji(Guild, _message, ReactionEmoji.Of(0, null, false))
            .IsNone.ShouldBeTrue();

    [Fact]
    public void AClear_RemovesEveryEmoji() =>
        ClearedReactions
            .All(Guild, _message)
            .ShouldBe(Some(new ClearedReactions(new GuildId(Guild), _message, None)));

    [Fact]
    public void AClearInADm_IsDropped() =>
        ClearedReactions.All(null, _message).IsNone.ShouldBeTrue();

    [Fact]
    public void AReaction_IsCopied()
    {
        var emoji = ReactionEmoji.Of(0, "👍", false);

        AddedReaction
            .Of(Guild, false, _channel, _message, _author, emoji)
            .Map(added => added.ShouldSucceed())
            .ShouldBe(
                Some(
                    new AddedReaction(
                        new ReactionKey(
                            new GuildId(Guild),
                            _channel,
                            _message,
                            _author,
                            emoji.ShouldSucceed()
                        )
                    )
                )
            );
    }

    [Fact]
    public void AReaction_WithAnEmojiThatCantBeStored_SaysWhy() =>
        AddedReaction
            .Of(Guild, false, _channel, _message, _author, ReactionEmoji.Of(0, null, false))
            .Map(added => added.IsFail)
            .ShouldBe(Some(true));

    [Fact]
    public void AReactionInADm_IsDropped() =>
        AddedReaction
            .Of(null, false, _channel, _message, _author, ReactionEmoji.Of(0, "👍", false))
            .IsNone.ShouldBeTrue();

    [Fact]
    public void ABotsReaction_IsDropped() =>
        AddedReaction
            .Of(Guild, true, _channel, _message, _author, ReactionEmoji.Of(0, "👍", false))
            .IsNone.ShouldBeTrue();
}
