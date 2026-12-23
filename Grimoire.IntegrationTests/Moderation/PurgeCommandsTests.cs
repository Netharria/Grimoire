// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Globalization;
using Grimoire.IntegrationTests.FakeDiscord;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary>
///     <c>/Purge All</c> and <c>/Purge User</c>. The channel's history is seeded straight into the fake.
/// </summary>
[Collection(TestCollections.Shared)]
public sealed class PurgeCommandsTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private FakeChannel Channel => this._bot.Guild.General;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>The newest messages go in one bulk delete, with the reply ephemeral and the reason set.</summary>
    [Fact]
    public async Task All_DeletesTheNewestMessagesInOneBulkDelete()
    {
        var ids = SeedRecent(10, Guild.User1);

        var reply = await PurgeAllAsync(5);

        reply.Description.ShouldBe("Purged 5 messages.");
        reply.IsEphemeral.ShouldBeTrue();
        var bulk = this._bot.Rest.Requests.Single(IsBulkDelete);
        BulkIds(bulk).ShouldBe(ids[^5..], true);
        bulk.AuditLogReason.ShouldBe($"/Purge by {Guild.Moderator.Username}");
        this._bot.Rest.HistoryIds(Channel).ShouldBe(ids[..5]);
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>One message uses the single delete, since bulk delete needs 2 to 100.</summary>
    [Fact]
    public async Task All_WithCountOne_UsesTheSingleDelete()
    {
        var ids = SeedRecent(3, Guild.User1);

        (await PurgeAllAsync(1)).Description.ShouldBe("Purged 1 message.");

        this._bot.Rest.Requests.Count(IsBulkDelete).ShouldBe(0);
        this._bot.Rest.HistoryIds(Channel).ShouldBe(ids[..2]);
    }

    /// <summary>The live paging and batching: three pages read, then three bulk deletes.</summary>
    [Fact]
    public async Task All_WithMoreThanOneHundred_DeletesThemAll()
    {
        SeedRecent(250, Guild.User1);

        var interaction = this._bot.RunSlashCommand(
            Channel,
            "purge",
            Guild.Moderator,
            SlashOption.Subcommand("all", SlashOption.Integer("count", 250))
        );

        var reply = await FakeReply.WaitForFinalAsync(this._bot.Rest, interaction, request =>
            request.Json?["embeds"]?[0]?["description"]?.GetValue<string>().StartsWith("Purged")
            == true
        );
        reply.Description.ShouldBe("Purged 250 messages.");

        this._bot.Rest.Requests.Count(IsBulkDelete).ShouldBe(3);
        this._bot.Rest.HistoryIds(Channel).ShouldBeEmpty();
    }

    /// <summary>Without Manage Messages the bot refuses, and nothing is deleted.</summary>
    [Fact]
    public async Task All_WhenTheBotLacksManageMessages_IsRefused()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild =>
            guild.BotPermissions =
                FakeGuild.ViewChannelPermission
                | FakeGuild.SendMessagesPermission
                | FakeGuild.EmbedLinksPermission
        );
        SeedRecent(3, Guild.User1);

        (await PurgeAllAsync(3)).Description.ShouldBe(
            "The bot did not have the needed permissions to execute this command."
        );

        this._bot.Rest.HistoryIds(Channel).Count.ShouldBe(3);
    }

    /// <summary>Discord only offers the command to members with Manage Messages.</summary>
    [Fact]
    public void Purge_IsRegisteredForManageMessagesOnly() =>
        this._bot.Rest.RegisteredCommands["purge"]["default_member_permissions"]!
            .ToString()
            .ShouldBe(FakeGuild.ManageMessagesPermission.ToString(CultureInfo.InvariantCulture));

    [Fact]
    public async Task All_WorksInsideAThread()
    {
        this._bot.Rest.SeedHistory(
            Guild.PublicThread,
            [.. RecentTimes(4).Select(at => (Guild.User1, at))]
        );

        (
            await FakeReply.WaitForAsync(
                this._bot.Rest,
                this._bot.RunSlashCommand(
                    Guild.PublicThread,
                    "purge",
                    Guild.Moderator,
                    SlashOption.Subcommand("all", SlashOption.Integer("count", 4))
                )
            )
        ).Description.ShouldBe("Purged 4 messages.");

        this._bot.Rest.HistoryIds(Guild.PublicThread).ShouldBeEmpty();
    }

    /// <summary>A purge is logged with who did it, how many and where.</summary>
    [Fact]
    public async Task All_IsLoggedToTheModLog()
    {
        await this._bot.ConfigureModerationAsync();
        SeedRecent(3, Guild.User1);

        await PurgeAllAsync(3);

        await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["description"]?.GetValue<string>()
            == $"{Guild.Moderator.Mention} purged 3 messages in {Channel.Mention}"
        );
    }

    [Fact]
    public async Task User_IsLoggedWithTheTarget()
    {
        await this._bot.ConfigureModerationAsync();
        SeedRecent(1, Guild.User1);

        await PurgeUserAsync(Guild.User1, 5);

        await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["description"]?.GetValue<string>()
            == $"{Guild.Moderator.Mention} purged 1 message from {Guild.User1.Mention} in {Channel.Mention}"
        );
    }

    [Fact]
    public async Task APurgeThatDeletesNothing_IsNotLogged()
    {
        await this._bot.ConfigureModerationAsync();

        await PurgeAllAsync(3);

        (await this._bot.SentAfterSettlingAsync(this._bot.IsModLogPost)).ShouldBeFalse();
    }

    [Fact]
    public void Count_HasAMinimumOfOne()
    {
        var subcommands = this._bot.Rest.RegisteredCommands["purge"]["options"]!.AsArray();
        foreach (var subcommand in subcommands)
            subcommand!["options"]!
                .AsArray()
                .Single(option => option!["name"]!.GetValue<string>() == "count")!["min_value"]!
                .GetValue<int>()
                .ShouldBe(1);
    }

    /// <summary>Only the target's newest messages go, and the reason names both members.</summary>
    [Fact]
    public async Task User_DeletesOnlyTheTargetsNewestMessages()
    {
        var ids = SeedAlternating(10);
        var user1Ids = ids.Where((_, index) => index % 2 == 0).ToArray();

        (await PurgeUserAsync(Guild.User1, 3)).Description.ShouldBe("Purged 3 messages.");

        var bulk = this._bot.Rest.Requests.Single(IsBulkDelete);
        BulkIds(bulk).ShouldBe(user1Ids[^3..], true);
        bulk.AuditLogReason.ShouldBe(
            $"/Purge of {Guild.User1.Username}'s messages by {Guild.Moderator.Username}"
        );
        this._bot.Rest.HistoryIds(Channel).ShouldBe(ids.Except(user1Ids[^3..]));
    }

    /// <summary>The target's messages behind the newest 100 in the channel should still be found.</summary>
    [Fact]
    public async Task User_FindsTheTargetsMessagesBehindTheNewestHundred()
    {
        this._bot.Rest.SeedHistory(
            Channel,
            [.. RecentTimes(2, 300).Select(at => (Guild.User1, at))]
        );
        SeedRecent(150, Guild.Moderator);

        (await PurgeUserAsync(Guild.User1, 10)).Description.ShouldBe("Purged 2 messages.");
    }

    /// <summary>
    ///     Text: the scan starts before the command's message, which goes with the purge uncounted, and the reply is a
    ///     DM.
    /// </summary>
    [Fact]
    public async Task Text_DeletesTheCommandsMessage_AndRepliesByDirectMessage()
    {
        var ids = SeedRecent(4, Guild.User1);

        var command = this._bot.SendMessage(Guild.Moderator, Channel, "!purge all 2");

        var dm = await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Post
            && request.Path == $"channels/{Guild.Moderator.Id + 1000}/messages"
        );
        dm.Json!["embeds"]![0]!["description"]!.GetValue<string>().ShouldBe("Purged 2 messages.");
        BulkIds(this._bot.Rest.Requests.Single(IsBulkDelete))
            .ShouldBe([command, ids[3], ids[2]], true);
        this._bot.Rest.HistoryIds(Channel).ShouldBe(ids[..2]);
    }

    private Task<FakeReply> PurgeAllAsync(int count) =>
        this._bot.RunSlashCommandAndWaitAsync(
            "purge",
            Guild.Moderator,
            SlashOption.Subcommand("all", SlashOption.Integer("count", count))
        );

    private Task<FakeReply> PurgeUserAsync(FakeUser target, int count) =>
        this._bot.RunSlashCommandAndWaitAsync(
            "purge",
            Guild.Moderator,
            SlashOption.Subcommand(
                "user",
                SlashOption.User("user", target),
                SlashOption.Integer("count", count)
            )
        );

    /// <summary>Recent messages, oldest first, a minute apart and all within the last few hours.</summary>
    private ulong[] SeedRecent(int count, FakeUser author) =>
        this._bot.Rest.SeedHistory(Channel, [.. RecentTimes(count).Select(at => (author, at))]);

    /// <summary>Messages alternating between user1 and the moderator, oldest first, starting with user1.</summary>
    private ulong[] SeedAlternating(int count) =>
        this._bot.Rest.SeedHistory(
            Channel,
            [
                .. RecentTimes(count)
                    .Select((at, index) => (index % 2 == 0 ? Guild.User1 : Guild.Moderator, at)),
            ]
        );

    private static IEnumerable<DateTimeOffset> RecentTimes(int count, int minutesAgo = 250) =>
        Enumerable.Range(0, count).Select(i => DateTimeOffset.UtcNow.AddMinutes(-minutesAgo + i));

    private bool IsBulkDelete(RecordedRequest request) =>
        request.Method == HttpMethod.Post
        && request.Path == $"channels/{Channel.Id}/messages/bulk-delete";

    private static ulong[] BulkIds(RecordedRequest request) =>
        [.. request.Json!["messages"]!.AsArray().Select(id => ulong.Parse(id!.ToString()))];
}
