// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Logging.Retention;
using Grimoire.IntegrationTests.FakeDiscord;
using Microsoft.Extensions.DependencyInjection;

namespace Grimoire.IntegrationTests.Logging;

/// <summary>Reactions on logged messages are saved, soft deleted when removed, and purged with their message.</summary>
[Collection(TestCollections.Logging)]
public sealed class ReactionTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private static readonly FakeEmoji _thumbsUp = new FakeEmoji.Standard("👍");
    private static readonly FakeEmoji _party = new FakeEmoji.Custom(1_100_000_000_000_000_301, "party", true);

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
        var messageId = await SendLoggedMessageAsync();

        this._bot.AddReaction(Guild.User1, Channel, messageId, _party);

        var reaction = (await WaitForReactionsAsync(messageId, reactions => reactions.Count == 1))
            .ShouldHaveSingleItem();
        reaction.UserId.ShouldBe(new UserId(Guild.User1.Id));
        reaction.GuildId.ShouldBe(new GuildId(Guild.Id));
        reaction.Emoji.ShouldBe(ReactionEmoji.Custom.Create(new EmojiId(1_100_000_000_000_000_301), "party", true)
            .ShouldSucceed());
        reaction.ReactedAt.ShouldBeGreaterThanOrEqualTo(before);
        reaction.RemovedAt.ShouldBeNull();

        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    [Fact]
    public async Task RemovingAReaction_SoftDeletesIt_AndReactingAgainRevivesIt()
    {
        var messageId = await SendLoggedMessageAsync();
        this._bot.AddReaction(Guild.User1, Channel, messageId, _thumbsUp);
        await WaitForReactionsAsync(messageId, reactions => reactions.Count == 1);

        this._bot.RemoveReaction(Guild.User1, Channel, messageId, _thumbsUp);
        var removed = (await WaitForReactionsAsync(messageId, reactions => reactions.All(r => r.RemovedAt != null)))
            .ShouldHaveSingleItem();
        removed.RemovedAt.ShouldNotBeNull();

        this._bot.AddReaction(Guild.User1, Channel, messageId, _thumbsUp);
        var revived = (await WaitForReactionsAsync(messageId, reactions => reactions.All(r => r.RemovedAt == null)))
            .ShouldHaveSingleItem();
        revived.RemovedAt.ShouldBeNull();
        revived.ReactedAt.ShouldBeGreaterThan(removed.ReactedAt);
    }

    [Fact]
    public async Task RemovingAnEmojiForEveryone_SoftDeletesOnlyThatEmoji()
    {
        var messageId = await SendLoggedMessageAsync();
        this._bot.AddReaction(Guild.User1, Channel, messageId, _thumbsUp);
        this._bot.AddReaction(Guild.Moderator, Channel, messageId, _thumbsUp);
        this._bot.AddReaction(Guild.User1, Channel, messageId, _party);
        await WaitForReactionsAsync(messageId, reactions => reactions.Count == 3);

        this._bot.RemoveEmoji(Channel, messageId, _thumbsUp);

        var reactions = await WaitForReactionsAsync(messageId,
            current => current.Count(reaction => reaction.RemovedAt != null) == 2);
        reactions.Where(reaction => reaction.RemovedAt != null).Select(reaction => reaction.Emoji.ToString())
            .ShouldAllBe(emoji => emoji == "👍");
        reactions.Single(reaction => reaction.RemovedAt == null).Emoji.ToString().ShouldBe("<a:party:1100000000000000301>");
    }

    [Fact]
    public async Task ClearingAllReactions_SoftDeletesEveryReactionOnTheMessage()
    {
        var messageId = await SendLoggedMessageAsync();
        this._bot.AddReaction(Guild.User1, Channel, messageId, _thumbsUp);
        this._bot.AddReaction(Guild.Moderator, Channel, messageId, _party);
        (await WaitForReactionsAsync(messageId, reactions => reactions.Count == 2)).Count.ShouldBe(2);

        this._bot.RemoveAllReactions(Channel, messageId);

        var reactions = await WaitForReactionsAsync(messageId, current => current.All(r => r.RemovedAt != null));
        reactions.Count.ShouldBe(2);
        reactions.ShouldAllBe(reaction => reaction.RemovedAt != null);
    }

    [Fact]
    public async Task ReactingToAMessageTheLogNeverSaved_SavesNothing()
    {
        const ulong unloggedMessageId = 1_100_000_000_000_009_999;

        this._bot.AddReaction(Guild.User1, Channel, unloggedMessageId, _thumbsUp);

        (await this._bot.AfterSettlingAsync(() => ReactionsAsync(unloggedMessageId))).ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>With the message log off, reactions on a logged message are neither saved nor marked removed.</summary>
    [Fact]
    public async Task WithTheMessageLogOff_ReactionsAreIgnored()
    {
        var messageId = await SendLoggedMessageAsync();
        this._bot.AddReaction(Guild.User1, Channel, messageId, _thumbsUp);
        await WaitForReactionsAsync(messageId, reactions => reactions.Count == 1);
        await this._bot.SetModuleAsync(Module.MessageLog, false);

        this._bot.AddReaction(Guild.Moderator, Channel, messageId, _party);
        this._bot.RemoveReaction(Guild.User1, Channel, messageId, _thumbsUp);

        var reactions = await this._bot.AfterSettlingAsync(() => ReactionsAsync(messageId));
        reactions.ShouldHaveSingleItem().RemovedAt.ShouldBeNull();
    }

    [Fact]
    public async Task PurgingOldMessages_DeletesTheirReactions_RemovedOrNot()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using (var seed = database.CreateDbContext())
        {
            seed.Messages.AddRange(Message(1, DateTimeOffset.UtcNow.AddDays(-40)), Message(2, DateTimeOffset.UtcNow));
            seed.Reactions.AddRange(
                Reaction(1, "👍", null),
                Reaction(1, "🎉", DateTimeOffset.UtcNow.AddDays(-39)),
                Reaction(2, "👍", null));
            await seed.SaveChangesAsync(cancellationToken);
        }

        await this._bot.RunEffectTickAsync<LogRetention>();

        await using var dbContext = database.CreateDbContext();
        (await dbContext.Reactions.Select(reaction => reaction.MessageId).ToListAsync(cancellationToken))
            .ShouldBe([new MessageId(2)]);
    }

    /// <summary>A reaction added and removed within the window is posted to the reaction removal log.</summary>
    [Fact]
    public async Task AReactionRemovedQuickly_IsPostedToTheReactionRemovalLog()
    {
        await SetLogAsync(GuildLogType.ReactionRemoved);
        var messageId = await SendLoggedMessageAsync();
        this._bot.AddReaction(Guild.User1, Channel, messageId, _thumbsUp);
        await WaitForReactionsAsync(messageId, reactions => reactions.Count == 1);

        this._bot.RemoveReaction(Guild.User1, Channel, messageId, _thumbsUp);

        var embed = await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["author"]?["name"]?.GetValue<string>().EndsWith($"Reaction removed in #{Channel.Name}") == true);
        var description = embed["description"]!.GetValue<string>();
        description.ShouldStartWith($"Reaction by {Guild.User1.Mention}: 👍 on a message by {Guild.Moderator.Mention}, removed ");
        description.ShouldContain(" after it was added.");
        embed["fields"]![0]!["value"]!.GetValue<string>().ShouldBe("```\nreact to this\n```");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A deleted message's log lists the reactions it had and who added them.</summary>
    [Fact]
    public async Task Delete_OfAMessageWithReactions_ListsThemInTheDeleteLog()
    {
        await SetLogAsync(GuildLogType.MessageDeleted);
        var messageId = await SendLoggedMessageAsync();
        this._bot.AddReaction(Guild.User1, Channel, messageId, _thumbsUp);
        await WaitForReactionsAsync(messageId, reactions => reactions.Count == 1);

        this._bot.DeleteMessage(messageId, Channel);

        var embed = await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["author"]?["name"]?.GetValue<string>() == $"Message deleted in #{Channel.Name}");
        embed["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == "Reactions")!["value"]!
            .GetValue<string>().ShouldBe($"👍 1: {Guild.User1.Mention}");
    }

    /// <summary>Bots' reactions aren't recorded, so their removals are never logged.</summary>
    [Fact]
    public async Task ABotsReaction_IsNotRecorded()
    {
        var messageId = await SendLoggedMessageAsync();

        this._bot.AddReaction(Guild.OtherBot, Channel, messageId, _thumbsUp);

        (await this._bot.AfterSettlingAsync(() => ReactionsAsync(messageId))).ShouldBeEmpty();
    }

    private async Task SetLogAsync(GuildLogType type)
        => (await this._bot.Services.GetRequiredService<SettingsModule>().SetLogChannelSetting(type,
            new GuildId(Guild.Id), new ModeratorId(Guild.Owner.Id), new ChannelId(Guild.ModLog.Id)))
            .ShouldBeSetOrUnchanged();

    private async Task<ulong> SendLoggedMessageAsync()
    {
        var messageId = this._bot.SendMessage(Guild.Moderator, Channel, "react to this");
        var logged = await GrimoireTestBot.EventuallyAsync(async () =>
        {
            await using var dbContext = database.CreateDbContext();
            return await dbContext.Messages.AnyAsync(message => message.Id == new MessageId(messageId));
        }, isLogged => isLogged);
        logged.ShouldBeTrue("the message log should save the message before anyone reacts to it");
        return messageId;
    }

    private Task<List<Reaction>> WaitForReactionsAsync(ulong messageId, Func<List<Reaction>, bool> isDone)
        => GrimoireTestBot.EventuallyAsync(() => ReactionsAsync(messageId), isDone);

    private async Task<List<Reaction>> ReactionsAsync(ulong messageId)
    {
        await using var dbContext = database.CreateDbContext();
        return await dbContext.Reactions.AsNoTracking()
            .Where(reaction => reaction.MessageId == new MessageId(messageId))
            .ToListAsync();
    }

    private Message Message(ulong id, DateTimeOffset createdAt) => new()
    {
        Id = new MessageId(id),
        UserId = new UserId(Guild.User1.Id),
        GuildId = new GuildId(Guild.Id),
        ChannelId = new ChannelId(Channel.Id),
        CreatedTimestamp = createdAt
    };

    private Reaction Reaction(ulong messageId, string emoji, DateTimeOffset? removedAt) => new()
    {
        MessageId = new MessageId(messageId),
        UserId = new UserId(Guild.User1.Id),
        GuildId = new GuildId(Guild.Id),
        Emoji = ReactionEmoji.Standard.Create(emoji).ShouldSucceed(),
        ReactedAt = DateTimeOffset.UtcNow.AddDays(-39),
        RemovedAt = removedAt
    };
}
