// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.MessageLogging;
using Grimoire.Features.Logging.Retention;
using Grimoire.IntegrationTests.FakeDiscord;
using LanguageExt;

namespace Grimoire.IntegrationTests.Logging;

/// <summary>Reactions on logged messages are saved, soft deleted when removed, and purged with their message.</summary>
[Collection(TestCollections.Logging)]
public sealed class ReactionTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private static readonly FakeEmoji _thumbsUp = new FakeEmoji.Standard("👍");
    private static readonly FakeEmoji _party = new FakeEmoji.Custom(
        1_100_000_000_000_000_301,
        "party",
        true
    );

    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private FakeChannel Channel => this._bot.Guild.General;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureMessageLogAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    [Fact]
    public async Task ReactingToALoggedMessage_SavesTheReaction()
    {
        var before = DateTimeOffset.UtcNow;
        var messageId = await this.SendLoggedMessageAsync();

        this._bot.AddReaction(this.Guild.User1, this.Channel, messageId, _party);

        var reaction = (
            await this.WaitForReactionsAsync(messageId, reactions => reactions.Count == 1)
        ).ShouldHaveSingleItem();
        reaction.User.ShouldBe(new UserId(this.Guild.User1.Id));
        reaction.Emoji.ShouldBe(
            ReactionEmoji
                .Custom.Create(
                    new EmojiId(1_100_000_000_000_000_301),
                    EmojiName.Create("party").ShouldSucceed(),
                    true
                )
                .ShouldSucceed()
        );
        reaction.ReactedAt.ShouldBeGreaterThanOrEqualTo(before);
        reaction.State.ShouldBeOfType<ReactionState.Present>();

        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    [Fact]
    public async Task RemovingAReaction_SoftDeletesIt_AndReactingAgainRevivesIt()
    {
        var messageId = await this.SendLoggedMessageAsync();
        this._bot.AddReaction(this.Guild.User1, this.Channel, messageId, _thumbsUp);
        await this.WaitForReactionsAsync(messageId, reactions => reactions.Count == 1);

        this._bot.RemoveReaction(this.Guild.User1, this.Channel, messageId, _thumbsUp);
        var removed = (
            await this.WaitForReactionsAsync(messageId, reactions =>
                reactions.ForAll(r => r.State is ReactionState.Removed)
            )
        ).ShouldHaveSingleItem();
        removed.State.ShouldBeOfType<ReactionState.Removed>();

        this._bot.AddReaction(this.Guild.User1, this.Channel, messageId, _thumbsUp);
        var revived = (
            await this.WaitForReactionsAsync(messageId, reactions =>
                reactions.ForAll(r => r.State is ReactionState.Present)
            )
        ).ShouldHaveSingleItem();
        revived.State.ShouldBeOfType<ReactionState.Present>();
        revived.ReactedAt.ShouldBeGreaterThan(removed.ReactedAt);
    }

    [Fact]
    public async Task RemovingAnEmojiForEveryone_SoftDeletesOnlyThatEmoji()
    {
        var messageId = await this.SendLoggedMessageAsync();
        this._bot.AddReaction(this.Guild.User1, this.Channel, messageId, _thumbsUp);
        this._bot.AddReaction(this.Guild.Moderator, this.Channel, messageId, _thumbsUp);
        this._bot.AddReaction(this.Guild.User1, this.Channel, messageId, _party);
        await this.WaitForReactionsAsync(messageId, reactions => reactions.Count == 3);

        this._bot.RemoveEmoji(this.Channel, messageId, _thumbsUp);

        var reactions = await this.WaitForReactionsAsync(messageId, current =>
            current.Count(reaction => reaction.State is ReactionState.Removed) == 2
        );
        reactions
            .Where(reaction => reaction.State is ReactionState.Removed)
            .Select(reaction => reaction.Emoji.ToString())
            .ShouldAllBe(emoji => emoji == "👍");
        reactions
            .Single(reaction => reaction.State is ReactionState.Present)
            .Emoji.ToString()
            .ShouldBe("<a:party:1100000000000000301>");
    }

    [Fact]
    public async Task ClearingAllReactions_SoftDeletesEveryReactionOnTheMessage()
    {
        var messageId = await this.SendLoggedMessageAsync();
        this._bot.AddReaction(this.Guild.User1, this.Channel, messageId, _thumbsUp);
        this._bot.AddReaction(this.Guild.Moderator, this.Channel, messageId, _party);
        (
            await this.WaitForReactionsAsync(messageId, reactions => reactions.Count == 2)
        ).Count.ShouldBe(2);

        this._bot.RemoveAllReactions(this.Channel, messageId);

        var reactions = await this.WaitForReactionsAsync(messageId, current =>
            current.ForAll(r => r.State is ReactionState.Removed)
        );
        reactions.Count.ShouldBe(2);
        reactions.ShouldAllBe(reaction => reaction.State is ReactionState.Removed);
    }

    [Fact]
    public async Task ReactingToAMessageTheLogNeverSaved_SavesNothing()
    {
        const ulong unloggedMessageId = 1_100_000_000_000_009_999;

        this._bot.AddReaction(this.Guild.User1, this.Channel, unloggedMessageId, _thumbsUp);

        (
            await this._bot.AfterSettlingAsync(() => this.ReactionsAsync(unloggedMessageId))
        ).ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>With the message log off, reactions on a logged message are neither saved nor marked removed.</summary>
    [Fact]
    public async Task WithTheMessageLogOff_ReactionsAreIgnored()
    {
        var messageId = await this.SendLoggedMessageAsync();
        this._bot.AddReaction(this.Guild.User1, this.Channel, messageId, _thumbsUp);
        await this.WaitForReactionsAsync(messageId, reactions => reactions.Count == 1);
        await this._bot.SetModuleAsync(Module.MessageLog, false);

        this._bot.AddReaction(this.Guild.Moderator, this.Channel, messageId, _party);
        this._bot.RemoveReaction(this.Guild.User1, this.Channel, messageId, _thumbsUp);

        var reactions = await this._bot.AfterSettlingAsync(() => this.ReactionsAsync(messageId));
        reactions.ShouldHaveSingleItem().State.ShouldBeOfType<ReactionState.Present>();
    }

    [Fact]
    public async Task PurgingOldMessages_DeletesTheirReactions_RemovedOrNot()
    {
        foreach (
            var (id, createdAt) in new[]
            {
                (1UL, DateTimeOffset.UtcNow.AddDays(-40)),
                (2UL, DateTimeOffset.UtcNow),
            }
        )
            await database.Rows.SaveMessageAsync(
                id,
                new GuildId(this.Guild.Id),
                new ChannelId(this.Channel.Id),
                new UserId(this.Guild.User1.Id),
                createdAt
            );
        await this.SeedReactionAsync(1, "👍", null);
        await this.SeedReactionAsync(1, "🎉", DateTimeOffset.UtcNow.AddDays(-39));
        await this.SeedReactionAsync(2, "👍", null);

        await this._bot.RunEffectTickAsync<LogRetention>();

        (await database.Rows.ReactedMessagesAsync()).ShouldBe([new MessageId(2)]);
    }

    /// <summary>A reaction added and removed within the window is posted to the reaction removal log.</summary>
    [Fact]
    public async Task AReactionRemovedQuickly_IsPostedToTheReactionRemovalLog()
    {
        await this.SetLogAsync(GuildLogType.ReactionRemoved);
        var messageId = await this.SendLoggedMessageAsync();
        this._bot.AddReaction(this.Guild.User1, this.Channel, messageId, _thumbsUp);
        await this.WaitForReactionsAsync(messageId, reactions => reactions.Count == 1);

        this._bot.RemoveReaction(this.Guild.User1, this.Channel, messageId, _thumbsUp);

        var embed = await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["author"]
                ?["name"]?.GetValue<string>()
                .EndsWith($"Reaction removed in #{this.Channel.Name}", StringComparison.Ordinal)
            == true
        );
        var description = embed["description"]!.GetValue<string>();
        description.ShouldStartWith(
            $"Reaction by {this.Guild.User1.Mention}: 👍 on a message by {this.Guild.Moderator.Mention}, removed "
        );
        description.ShouldContain(" after it was added.");
        embed["fields"]![0]!["value"]!.GetValue<string>().ShouldBe("```\nreact to this\n```");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A deleted message's log lists the reactions it had and who added them.</summary>
    [Fact]
    public async Task Delete_OfAMessageWithReactions_ListsThemInTheDeleteLog()
    {
        await this.SetLogAsync(GuildLogType.MessageDeleted);
        var messageId = await this.SendLoggedMessageAsync();
        this._bot.AddReaction(this.Guild.User1, this.Channel, messageId, _thumbsUp);
        await this.WaitForReactionsAsync(messageId, reactions => reactions.Count == 1);

        this._bot.DeleteMessage(messageId, this.Channel);

        var embed = await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["author"]?["name"]?.GetValue<string>()
            == $"Message deleted in #{this.Channel.Name}"
        );
        embed["fields"]!
            .AsArray()
            .Single(field => field!["name"]!.GetValue<string>() == "Reactions")!["value"]!
            .GetValue<string>()
            .ShouldBe($"👍 1: {this.Guild.User1.Mention}");
    }

    /// <summary>Bots' reactions aren't recorded, so their removals are never logged.</summary>
    [Fact]
    public async Task ABotsReaction_IsNotRecorded()
    {
        var messageId = await this.SendLoggedMessageAsync();

        this._bot.AddReaction(this.Guild.OtherBot, this.Channel, messageId, _thumbsUp);

        (await this._bot.AfterSettlingAsync(() => this.ReactionsAsync(messageId))).ShouldBeEmpty();
    }

    private async Task SetLogAsync(GuildLogType type) =>
        await this._bot.SetLogChannelAsync(type, this.Guild.ModLog);

    private async Task<ulong> SendLoggedMessageAsync()
    {
        var messageId = this._bot.SendMessage(this.Guild.Moderator, this.Channel, "react to this");
        var logged = await GrimoireTestBot.EventuallyAsync(
            () => database.Rows.IsSavedAsync(messageId),
            isLogged => isLogged
        );
        logged.ShouldBeTrue("the message log should save the message before anyone reacts to it");
        return messageId;
    }

    private Task<Seq<StoredReaction>> WaitForReactionsAsync(
        ulong messageId,
        Func<Seq<StoredReaction>, bool> isDone
    ) => GrimoireTestBot.EventuallyAsync(() => this.ReactionsAsync(messageId), isDone);

    private Task<Seq<StoredReaction>> ReactionsAsync(ulong messageId) =>
        database.Rows.ReactionsAsync(messageId);

    private async Task SeedReactionAsync(ulong messageId, string emoji, DateTimeOffset? removedAt)
    {
        var key = new ReactionKey(
            new GuildId(this.Guild.Id),
            new ChannelId(this.Channel.Id),
            new MessageId(messageId),
            new UserId(this.Guild.User1.Id),
            ReactionEmoji.Standard.Create(emoji).ShouldSucceed()
        );
        (
            await database.Rows.Execute(
                MessageLogSql.AddReaction(key, DateTimeOffset.UtcNow.AddDays(-39))
            )
        ).ShouldBe(1);
        if (removedAt is { } at)
            (
                await database.Rows.Execute(
                    MessageLogSql.ClearReactions(key.Message, key.Emoji, at)
                )
            ).ShouldBe(1);
    }
}
