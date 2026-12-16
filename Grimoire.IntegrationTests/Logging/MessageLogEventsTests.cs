// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Net;
using System.Text.Json.Nodes;
using Grimoire.Features.Shared.Attachments;
using Grimoire.IntegrationTests.FakeDiscord;
using Microsoft.Extensions.DependencyInjection;
using Serilog.Events;

namespace Grimoire.IntegrationTests.Logging;

/// <summary>
///     Message edits, deletes and bulk deletes, and the message-log posts they cause. The three logs point at
///     <c>#modlog</c>; posts are told apart by their embed titles.
/// </summary>
[Collection(TestCollections.Logging)]
public sealed class MessageLogEventsTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private FakeChannel Channel => this._bot.Guild.General;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
        await this._bot.ConfigureMessageLogAsync();
        var settings = this._bot.Services.GetRequiredService<SettingsModule>();
        foreach (var logType in new[]
                 {
                     GuildLogType.MessageEdited, GuildLogType.MessageDeleted, GuildLogType.BulkMessageDeleted
                 })
            (await settings.SetLogChannelSetting(logType, new GuildId(Guild.Id), new ModeratorId(Guild.Owner.Id),
                new ChannelId(Guild.ModLog.Id))).ShouldBeSetOrUnchanged();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>An edit is recorded and logged with the content before and after.</summary>
    [Fact]
    public async Task Edit_IsRecorded_AndLoggedWithBeforeAndAfter()
    {
        var messageId = await SendLoggedAsync("before");

        this._bot.EditMessage(messageId, Guild.User1, Channel, "after");

        var embed = await WaitForLogAsync($"Message edited in #{Channel.Name}");
        Field(embed, "Channel").ShouldBe(Channel.Mention);
        Field(embed, "Message Id").ShouldBe(messageId.ToString());
        Field(embed, "Author").ShouldBe(Guild.User1.Mention);
        Field(embed, "Before").ShouldBe("before");
        Field(embed, "After").ShouldBe("after");
        (await HistoryOfAsync<MessageEditedEntry>(messageId)).ShouldHaveSingleItem().Content.ToString()
            .ShouldBe("after");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>An edit of an unlogged message, and the bot's own edits, are ignored.</summary>
    [Theory]
    [InlineData("unlogged")]
    [InlineData("bot")]
    public async Task Edits_TheLogDoesNotTrack_AreIgnored(string situation)
    {
        if (situation == "unlogged")
            this._bot.EditMessage(1_100_000_000_000_008_001, Guild.User1, Channel, "new");
        else
            this._bot.EditMessage(1_100_000_000_000_008_002, Guild.Bot, Channel, "new");

        (await this._bot.SentAfterSettlingAsync(IsLog("Message edited"))).ShouldBeFalse();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>An edit that only changes letter case is an edit.</summary>
    [Fact]
    public async Task Edit_ThatOnlyChangesCase_IsLogged()
    {
        var messageId = await SendLoggedAsync("Hello There");

        this._bot.EditMessage(messageId, Guild.User1, Channel, "hello there");

        var embed = await WaitForLogAsync($"Message edited in #{Channel.Name}");
        Field(embed, "Before").ShouldBe("Hello There");
        Field(embed, "After").ShouldBe("hello there");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A delete is recorded and logged with the author and the last known content.</summary>
    [Fact]
    public async Task Delete_IsRecorded_AndLoggedWithTheContent()
    {
        var messageId = await SendLoggedAsync("say goodbye");

        this._bot.DeleteMessage(messageId, Channel);

        var embed = await WaitForLogAsync($"Message deleted in #{Channel.Name}");
        Field(embed, "Author").ShouldBe(Guild.User1.Mention);
        Field(embed, "**Content**").ShouldBe("say goodbye");
        embed["fields"]!.AsArray().Select(f => f!["name"]!.GetValue<string>()).ShouldNotContain("Deleted By");
        (await HistoryOfAsync<MessageDeletedEntry>(messageId)).ShouldHaveSingleItem();
    }

    /// <summary>
    ///     Attachments are stored by their full signed URL: a deleted image is downloaded from it and re-uploaded with
    ///     the log, and other files are listed by name.
    /// </summary>
    [Fact]
    public async Task Delete_WithAttachments_ReuploadsTheImage_AndListsTheOtherFiles()
    {
        var messageId = this._bot.SendMessage(Guild.User1, Channel, "look", "cat.png", "notes.txt");
        var stored = await GrimoireTestBot.EventuallyAsync(async () =>
        {
            await using var dbContext = database.CreateDbContext();
            return await dbContext.Attachments.Where(attachment => attachment.MessageId == new MessageId(messageId))
                .Select(attachment => attachment.AttachmentUrl.Value)
                .ToListAsync(TestContext.Current.CancellationToken);
        }, urls => urls.Count == 2);
        stored.ShouldAllBe(url => url.StartsWith("https://cdn.discordapp.com/attachments/") && url.Contains("?ex="));

        this._bot.DeleteMessage(messageId, Channel);

        var post = await this._bot.Rest.WaitForRequestAsync(request => this._bot.IsModLogPost(request)
                                                                       && request.Json?["embeds"]?[0]?["author"]?[
                                                                               "name"]
                                                                           ?.GetValue<string>() ==
                                                                       $"Message deleted in #{Channel.Name}");
        var embeds = post.Json!["embeds"]!.AsArray();
        embeds.Select(embed => embed!["image"]?["url"]?.GetValue<string>()).OfType<string>()
            .ShouldHaveSingleItem().ShouldStartWith("attachment://");
        embeds.SelectMany(embed => embed!["fields"]!.AsArray())
            .Single(field => field!["name"]!.GetValue<string>() == "Non-Image Attachments")!["value"]!
            .GetValue<string>()
            .ShouldContain("notes.txt");
        post.Files.ShouldHaveSingleItem();
        this._bot.Cdn.Downloads.ShouldContain(uri =>
            uri.OriginalString == stored.Single(url => url.Contains("cat.png")));
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>
    ///     A long message with four images fits in one post under Discord's 6,000-character cap on a message's embeds:
    ///     only the first embed carries the text.
    /// </summary>
    [Fact]
    public async Task Delete_OfALongMessageWithFourImages_FitsInOnePost()
    {
        var text = string.Join(' ', Enumerable.Repeat("words", 330));
        var messageId = await SendLoggedWithAttachmentsAsync(text, "a.png", "b.png", "c.png", "d.png");

        this._bot.DeleteMessage(messageId, Channel);

        var embeds = (await WaitForDeleteLogPostAsync()).Json!["embeds"]!.AsArray();
        embeds.Count.ShouldBe(4);
        embeds.Sum(embed => EmbedLength(embed!)).ShouldBeLessThanOrEqualTo(6000);
        embeds.Skip(1).ShouldAllBe(embed => embed!["fields"] == null || embed["fields"]!.AsArray().Count == 0);
        embeds.Select(embed => embed!["url"]!.GetValue<string>()).Distinct().ShouldHaveSingleItem("one gallery");
    }

    /// <summary>A file over the upload limit is listed instead of uploaded, and the log is still posted.</summary>
    [Fact]
    public async Task Delete_WithAnImageTooLargeToUpload_ListsIt_AndStillLogs()
    {
        this._bot.Cdn.ClaimSize("huge.png", LiveAttachmentIO.MaxFileSize + 1);
        var messageId = await SendLoggedWithAttachmentsAsync("look", "small.png", "huge.png");

        this._bot.DeleteMessage(messageId, Channel);

        var post = await WaitForDeleteLogPostAsync();
        post.Files.ShouldHaveSingleItem().Key.ShouldBe("attachment0.png");
        FieldsOf(post).ShouldContain(("Failed to download these images.", "**huge.png**"));
    }

    /// <summary>
    ///     An upper-case extension is still an image, listed once and not also as a non-image. The upload name
    ///     has one dot, and the signed query string stays out of the names.
    /// </summary>
    [Fact]
    public async Task Delete_WithAnUpperCaseExtension_TreatsItAsAnImage()
    {
        var messageId = await SendLoggedWithAttachmentsAsync("look", "CAT.PNG", "notes.txt");

        this._bot.DeleteMessage(messageId, Channel);

        var post = await WaitForDeleteLogPostAsync();
        post.Files.ShouldHaveSingleItem().Key.ShouldBe("attachment0.png");
        FieldsOf(post).ShouldContain(("Attachments", "**CAT.PNG**"));
        FieldsOf(post).ShouldContain(("Non-Image Attachments", "**notes.txt**"));
    }

    /// <summary>An attachment stored by file name only can't be downloaded, but it's listed.</summary>
    [Fact]
    public async Task Delete_WithAnAttachmentStoredByNameOnly_StillLogs()
    {
        const ulong oldMessage = 1_100_000_000_000_008_030;
        await using (var seed = database.CreateDbContext())
        {
            seed.Messages.Add(new Message
            {
                Id = new MessageId(oldMessage),
                UserId = new UserId(Guild.User1.Id),
                GuildId = new GuildId(Guild.Id),
                ChannelId = new ChannelId(Channel.Id),
                CreatedTimestamp = DateTimeOffset.UtcNow.AddDays(-3),
                Attachments =
                [
                    new Attachment
                    {
                        Id = new AttachmentId(1_100_000_000_000_008_031),
                        MessageId = new MessageId(oldMessage),
                        AttachmentUrl = AttachmentUrl.Create("old.png")
                    }
                ]
            });
            await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        this._bot.DeleteMessage(oldMessage, Channel);

        FieldsOf(await WaitForDeleteLogPostAsync()).ShouldContain(("Failed to download these images.", "**old.png**"));
    }

    /// <summary>
    ///     A log post that gets a 5xx isn't retried: the log is lost, and the publisher moves straight on.
    /// </summary>
    [Fact]
    public async Task Delete_WithAnImage_WhosePostFails_IsNotPostedTwice()
    {
        var messageId = await SendLoggedWithAttachmentsAsync("look", "cat.png");

        this._bot.Rest.FailOnce(HttpMethod.Post, $"channels/{Guild.ModLog.Id}/messages",
            FakeDiscordRest.Error(HttpStatusCode.InternalServerError, 0, "Internal Server Error"));
        this._bot.DeleteMessage(messageId, Channel);

        var lost = await this._bot.Logs.WaitForAsync(log => log.MessageTemplate.Text.StartsWith(
            "A guild log post was lost", StringComparison.Ordinal), TimeSpan.FromSeconds(10));
        lost.Level.ShouldBe(LogEventLevel.Warning);
        await this._bot.SettleAsync();
        var posts = this._bot.Rest.Requests.Where(this._bot.IsModLogPost).ToList();
        posts.Count.ShouldBe(1, string.Join("\n---\n", posts.Select(post => post.Body)));
    }

    /// <summary>
    ///     The edit log shows the stored avatar, so it never looks up the author, on or off. The author has left, so a
    ///     lookup couldn't be answered from the member cache and would show as a REST request.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Edit_LooksUpNoAvatar(bool editLogOn)
    {
        var messageId = await SendLoggedAsync("before");
        this._bot.MemberLeaves(Guild.User1);
        if (!editLogOn)
            (await this._bot.Services.GetRequiredService<SettingsModule>().SetLogChannelSetting(
                GuildLogType.MessageEdited, new GuildId(Guild.Id), new ModeratorId(Guild.Owner.Id),
                null, TestContext.Current.CancellationToken)).ShouldBeSetOrUnchanged();
        var memberLookup = $"guilds/{Guild.Id}/members/{Guild.User1.Id}";
        var lookupsBefore = this._bot.Rest.Requests.Count(request => request.Path == memberLookup);

        this._bot.EditMessage(messageId, Guild.User1, Channel, "after");

        (await GrimoireTestBot.EventuallyAsync(async () => await HistoryOfAsync<MessageEditedEntry>(messageId),
            entries => entries.Count > 0)).ShouldNotBeEmpty();
        if (editLogOn)
            await WaitForLogAsync($"Message edited in #{Channel.Name}");
        else
            (await this._bot.SentAfterSettlingAsync(IsLog("Message edited"))).ShouldBeFalse();
        this._bot.Rest.Requests.Count(request => request.Path == memberLookup).ShouldBe(lookupsBefore);
    }

    private async Task<ulong> SendLoggedWithAttachmentsAsync(string content, params string[] fileNames)
    {
        var messageId = this._bot.SendMessage(Guild.User1, Channel, content, fileNames);
        (await GrimoireTestBot.EventuallyAsync(async () =>
        {
            await using var dbContext = database.CreateDbContext();
            return await dbContext.Attachments.CountAsync(attachment =>
                attachment.MessageId == new MessageId(messageId));
        }, count => count == fileNames.Length)).ShouldBe(fileNames.Length);
        return messageId;
    }

    private Task<RecordedRequest> WaitForDeleteLogPostAsync()
        => this._bot.Rest.WaitForRequestAsync(request => this._bot.IsModLogPost(request)
                                                         && request.Json?["embeds"]?[0]?["author"]?["name"]
                                                             ?.GetValue<string>() ==
                                                         $"Message deleted in #{Channel.Name}");

    private static List<(string, string)> FieldsOf(RecordedRequest post)
        =>
        [
            .. post.Json!["embeds"]!.AsArray().SelectMany(embed => embed!["fields"]?.AsArray() ?? [])
                .Select(field => (field!["name"]!.GetValue<string>(), field["value"]!.GetValue<string>()))
        ];

    /// <summary>What Discord counts toward the 6,000: title, description, field names and values, footer and author.</summary>
    private static int EmbedLength(JsonNode embed)
        => (embed["title"]?.GetValue<string>().Length ?? 0)
           + (embed["description"]?.GetValue<string>().Length ?? 0)
           + (embed["footer"]?["text"]?.GetValue<string>().Length ?? 0)
           + (embed["author"]?["name"]?.GetValue<string>().Length ?? 0)
           + (embed["fields"]?.AsArray().Sum(field => field!["name"]!.GetValue<string>().Length
                                                      + field["value"]!.GetValue<string>().Length) ?? 0);

    /// <summary>A log post that times out loses that log only; the publisher keeps posting the rest.</summary>
    [Fact]
    public async Task AfterALogPostTimesOut_LaterLogsAreStillPosted()
    {
        var first = await SendLoggedAsync("times out");
        var second = await SendLoggedAsync("gets through");
        var timedOut = this._bot.Rest.TimeOutOnce(HttpMethod.Post, $"channels/{Guild.ModLog.Id}/messages");

        this._bot.DeleteMessage(first, Channel);
        await timedOut.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        this._bot.DeleteMessage(second, Channel);

        await this._bot.Rest.WaitForRequestAsync(request => this._bot.IsModLogPost(request)
                                                            && request.Body?.Contains("gets through",
                                                                StringComparison.Ordinal) == true);
    }

    /// <summary>The bot's own posts aren't saved: purging its old log posts logs nothing.</summary>
    [Fact]
    public async Task TheBotsOwnMessages_AreNotSaved()
    {
        var botPost = this._bot.SendMessage(Guild.Bot, Channel, "a log post");
        await SendLoggedAsync("a member's message");
        await this._bot.SettleAsync();

        await using var dbContext = database.CreateDbContext();
        (await dbContext.Messages.AnyAsync(message => message.Id == new MessageId(botPost),
                TestContext.Current.CancellationToken))
            .ShouldBeFalse();
    }

    /// <summary>
    ///     A stored post by the bot, too old to be cached, is recognised by its stored author, and its delete isn't
    ///     logged.
    /// </summary>
    [Fact]
    public async Task Delete_OfAnUncachedPostByTheBot_IsIgnored()
    {
        const ulong botPost = 1_100_000_000_000_008_010;
        await using (var seed = database.CreateDbContext())
        {
            seed.Messages.Add(new Message
            {
                Id = new MessageId(botPost),
                UserId = new UserId(Guild.Bot.Id),
                GuildId = new GuildId(Guild.Id),
                ChannelId = new ChannelId(Channel.Id),
                CreatedTimestamp = DateTimeOffset.UtcNow.AddDays(-30)
            });
            await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        this._bot.DeleteMessage(botPost, Channel);

        (await this._bot.SentAfterSettlingAsync(IsLog("Message deleted"))).ShouldBeFalse();
        (await HistoryOfAsync<MessageDeletedEntry>(botPost)).ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>When the audit log shows a moderator deleted it, that's recorded and shown.</summary>
    [Fact]
    public async Task Delete_ByAModerator_IsAttributed()
    {
        var messageId = await SendLoggedAsync("rule breaking");
        this._bot.Rest.AddAuditLogEntry(FakeDiscordRest.MessageDeleteAuditAction, Guild.Moderator, Guild.User1.Id, null,
            new JsonObject { ["channel_id"] = FakeUser.Snowflake(Channel.Id), ["count"] = "1" });

        this._bot.DeleteMessage(messageId, Channel);

        var embed = await WaitForLogAsync($"Message deleted in #{Channel.Name}");
        Field(embed, "Deleted By").ShouldBe(Guild.Moderator.Mention);
        (await HistoryOfAsync<MessageDeletedByModeratorEntry>(messageId)).ShouldHaveSingleItem()
            .ModeratorId.ShouldBe(new ModeratorId(Guild.Moderator.Id));
    }

    /// <summary>A deleted-by-moderator entry keeps its moderator id.</summary>
    [Fact]
    public async Task DeletedByModeratorEntry_KeepsItsModerator()
    {
        var messageId = await SendLoggedAsync("rule breaking");
        var moderator = new ModeratorId(Guild.Moderator.Id);
        await using (var seed = database.CreateDbContext())
        {
            seed.MessageHistory.Add(new MessageDeletedByModeratorEntry
            {
                MessageId = new MessageId(messageId), ModeratorId = moderator, Timestamp = DateTimeOffset.UtcNow
            });
            await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        (await HistoryOfAsync<MessageDeletedByModeratorEntry>(messageId)).ShouldHaveSingleItem().ModeratorId
            .ShouldBe(moderator);
    }

    /// <summary>Deleting a message the log never saved posts nothing.</summary>
    [Fact]
    public async Task Delete_OfAnUnloggedMessage_IsIgnored()
    {
        this._bot.DeleteMessage(1_100_000_000_000_008_003, Channel);

        (await this._bot.SentAfterSettlingAsync(IsLog("Message deleted"))).ShouldBeFalse();
    }

    /// <summary>A bulk delete is recorded and logged once, with every message in an attached dump.</summary>
    [Fact]
    public async Task BulkDelete_IsRecorded_AndLoggedWithADump()
    {
        var ids = new[] { await SendLoggedAsync("one"), await SendLoggedAsync("two"), await SendLoggedAsync("three") };

        this._bot.BulkDeleteMessages(Channel, ids);

        var post = await this._bot.Rest.WaitForRequestAsync(request => this._bot.IsModLogPost(request)
                                                                       && request.Json?["embeds"]?[0]?["title"]
                                                                           ?.GetValue<string>() ==
                                                                       "Bulk message delete");
        post.Json!["embeds"]![0]!["description"]!.GetValue<string>()
            .ShouldBe($"**Messages deleted:** 3 · **Saved in the log:** 3\n**Channel:** {Channel.Mention}\n"
                      + "The saved messages are in the attached file.");
        var dump = post.Files.ShouldHaveSingleItem().Value;
        foreach (var (id, content) in ids.Zip(["one", "two", "three"]))
            dump.ShouldContain($"message `{id}`\n\n```\n{content}\n```\n");
        foreach (var id in ids)
            (await HistoryOfAsync<MessageDeletedEntry>(id)).ShouldHaveSingleItem();
    }

    /// <summary>The dump names each author, not a raw mention, in message order.</summary>
    [Fact]
    public async Task BulkDelete_DumpNamesTheAuthors_InMessageOrder()
    {
        var ids = new[] { await SendLoggedAsync("one"), await SendLoggedAsync("two"), await SendLoggedAsync("three") };

        this._bot.BulkDeleteMessages(Channel, [.. ids.Reverse()]);

        var post = await this._bot.Rest.WaitForRequestAsync(request => this._bot.IsModLogPost(request)
                                                                       && request.Json?["embeds"]?[0]?["title"]
                                                                           ?.GetValue<string>() ==
                                                                       "Bulk message delete");
        var dump = post.Files.ShouldHaveSingleItem().Value;
        dump.ShouldContain($"**user1** (`{Guild.User1.Id}`) · message `{ids[0]}`\n");
        dump.IndexOf("```\none\n", StringComparison.Ordinal)
            .ShouldBeLessThan(dump.IndexOf("```\ntwo\n", StringComparison.Ordinal));
        dump.IndexOf("```\ntwo\n", StringComparison.Ordinal)
            .ShouldBeLessThan(dump.IndexOf("```\nthree\n", StringComparison.Ordinal));
        this._bot.Rest.Requests.ShouldNotContain(request =>
            request.Path.StartsWith($"guilds/{Guild.Id}/members/", StringComparison.Ordinal)
            && request.Method == HttpMethod.Get);
    }

    /// <summary>With the delete log off, the history is still kept, but nothing is downloaded.</summary>
    [Fact]
    public async Task Delete_WithTheDeleteLogOff_RecordsIt_ButDownloadsNothing()
    {
        (await this._bot.Services.GetRequiredService<SettingsModule>().SetLogChannelSetting(GuildLogType.MessageDeleted,
                new GuildId(Guild.Id), new ModeratorId(Guild.Owner.Id), null, TestContext.Current.CancellationToken))
            .ShouldBeSetOrUnchanged();
        var messageId = await SendLoggedWithAttachmentsAsync("look", "cat.png");

        this._bot.DeleteMessage(messageId, Channel);

        (await GrimoireTestBot.EventuallyAsync(() => HistoryOfAsync<MessageDeletedEntry>(messageId),
                rows => rows.Count == 1))
            .ShouldHaveSingleItem();
        await this._bot.SettleAsync();
        this._bot.Cdn.Downloads.ShouldBeEmpty();
    }

    /// <summary>A log channel the bot can't post in is reported to the guild.</summary>
    [Fact]
    public async Task ALogChannelTheBotCannotPostIn_IsReportedToTheGuild()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild => guild.BotPermissions =
            FakeGuild.ViewChannelPermission | FakeGuild.SendMessagesPermission | FakeGuild.EmbedLinksPermission);
        await this._bot.ConfigureModerationAsync();
        await this._bot.ConfigureMessageLogAsync();
        await PointLogAtAsync(GuildLogType.MessageEdited, Guild.Private.Id);
        var messageId = await SendLoggedAsync("before");

        this._bot.EditMessage(messageId, Guild.User1, Channel, "after");

        await this._bot.WaitForModLogEmbedAsync(embed => embed["description"]?.GetValue<string>()?.StartsWith(
            $"I can't post the edit log in {Guild.Private.Mention}.", StringComparison.Ordinal) == true);
    }

    /// <summary>A log channel that was deleted is reported to the guild.</summary>
    [Fact]
    public async Task ADeletedLogChannel_IsReportedToTheGuild()
    {
        const ulong deletedChannel = 1_100_000_000_000_000_298;
        await PointLogAtAsync(GuildLogType.MessageEdited, deletedChannel);
        var messageId = await SendLoggedAsync("before");

        this._bot.EditMessage(messageId, Guild.User1, Channel, "after");

        await this._bot.WaitForModLogEmbedAsync(embed => embed["description"]?.GetValue<string>()?.StartsWith(
                                                             $"The edit log is set to a channel that no longer exists (<#{deletedChannel}>)",
                                                             StringComparison.Ordinal)
                                                         == true);
    }

    private async Task PointLogAtAsync(GuildLogType logType, ulong channelId)
        => (await this._bot.Services.GetRequiredService<SettingsModule>().SetLogChannelSetting(logType,
            new GuildId(Guild.Id), new ModeratorId(Guild.Owner.Id), new ChannelId(channelId))).ShouldBeSetOrUnchanged();

    /// <summary>A failed save is raised as an error, named as the message pipeline's log step.</summary>
    [Fact]
    public async Task AMessageThatCannotBeSaved_IsRaisedAsAnError()
    {
        await using var dbContext = database.CreateDbContext();
        var messages = dbContext.Model.FindEntityType(typeof(Message))!;
        var table = $"\"{messages.GetSchema() ?? "public"}\".\"{messages.GetTableName()}\"";
        await dbContext.Database.ExecuteSqlRawAsync(
            $"""ALTER TABLE {table} ADD CONSTRAINT "TestRefusesMessages" CHECK (false) NOT VALID""",
            TestContext.Current.CancellationToken);
        try
        {
            this._bot.SendMessage(Guild.User1, Channel, "lost");

            await this._bot.Logs.WaitForAsync(logEvent => logEvent.Level == LogEventLevel.Error
                                                          && logEvent.RenderMessage()
                                                              .Contains("MessageCreated.message_log",
                                                                  StringComparison.Ordinal),
                TimeSpan.FromSeconds(10));
        }
        finally
        {
            await dbContext.Database.ExecuteSqlRawAsync(
                $"""ALTER TABLE {table} DROP CONSTRAINT "TestRefusesMessages" """,
                TestContext.Current.CancellationToken);
        }
    }

    /// <summary>With the message log off, nothing is recorded or posted.</summary>
    [Fact]
    public async Task WithTheMessageLogOff_EditsAndDeletesAreIgnored()
    {
        var messageId = await SendLoggedAsync("before");
        await this._bot.SetModuleAsync(Module.MessageLog, false);

        this._bot.EditMessage(messageId, Guild.User1, Channel, "after");
        this._bot.DeleteMessage(messageId, Channel);

        (await this._bot.SentAfterSettlingAsync(IsLog("Message "))).ShouldBeFalse();
        (await HistoryOfAsync<MessageEditedEntry>(messageId)).ShouldBeEmpty();
        (await HistoryOfAsync<MessageDeletedEntry>(messageId)).ShouldBeEmpty();
    }

    /// <summary>After a restart the message isn't cached, but the stored author is enough for the mention.</summary>
    [Fact]
    public async Task Delete_OfAnUncachedMessage_StillNamesTheAuthor()
    {
        const ulong oldMessage = 1_100_000_000_000_008_020;
        await using (var seed = database.CreateDbContext())
        {
            seed.Messages.Add(new Message
            {
                Id = new MessageId(oldMessage),
                UserId = new UserId(Guild.User1.Id),
                GuildId = new GuildId(Guild.Id),
                ChannelId = new ChannelId(Channel.Id),
                CreatedTimestamp = DateTimeOffset.UtcNow.AddDays(-3)
            });
            await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        this._bot.DeleteMessage(oldMessage, Channel);

        Field(await WaitForLogAsync($"Message deleted in #{Channel.Name}"), "Author").ShouldBe(Guild.User1.Mention);
    }

    /// <summary>
    ///     A long edit goes out as two posts, one with Before and one with After, to fit Discord's 6,000-character cap
    ///     on a message's embeds.
    /// </summary>
    [Fact]
    public async Task Edit_ThatIsLong_SendsBeforeAndAfterInSeparatePosts()
    {
        var before = string.Join(' ', Enumerable.Repeat("before", 430));
        var after = string.Join(' ', Enumerable.Repeat("after!", 430));
        var messageId = await SendLoggedAsync(before);

        this._bot.EditMessage(messageId, Guild.User1, Channel, after);

        var posts = await GrimoireTestBot.EventuallyAsync(() => Task.FromResult(this._bot.Rest.Requests
                .Where(this._bot.IsModLogPost)
                .Select(request => request.Json!["embeds"]![0]!)
                .Where(embed => embed["author"]?["name"]?.GetValue<string>() == $"Message edited in #{Channel.Name}")
                .ToList()),
            found => found.Count >= 2);
        posts.Count.ShouldBe(2);
        FieldNames(posts[0]).ShouldContain("Before");
        FieldNames(posts[0]).ShouldNotContain("After");
        FieldNames(posts[1]).ShouldContain("After");
        FieldNames(posts[1]).ShouldNotContain("Before");
    }

    private async Task<ulong> SendLoggedAsync(string content)
    {
        var messageId = this._bot.SendMessage(Guild.User1, Channel, content);
        (await GrimoireTestBot.EventuallyAsync(async () =>
        {
            await using var dbContext = database.CreateDbContext();
            return await dbContext.Messages.AnyAsync(message => message.Id == new MessageId(messageId));
        }, saved => saved)).ShouldBeTrue();
        return messageId;
    }

    private Task<JsonNode> WaitForLogAsync(string title)
        => this._bot.WaitForModLogEmbedAsync(embed => embed["author"]?["name"]?.GetValue<string>() == title);

    private Func<RecordedRequest, bool> IsLog(string titleStart)
        => request => this._bot.IsModLogPost(request)
                      && request.Json?["embeds"]?[0]?["author"]?["name"]?.ToString()
                          .StartsWith(titleStart, StringComparison.Ordinal) == true;

    private async Task<List<T>> HistoryOfAsync<T>(ulong messageId) where T : MessageHistoryEntry
    {
        await using var dbContext = database.CreateDbContext();
        return await dbContext.MessageHistory.OfType<T>().Where(entry => entry.MessageId == new MessageId(messageId))
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    private static string[] FieldNames(JsonNode embed)
        => [.. embed["fields"]!.AsArray().Select(field => field!["name"]!.GetValue<string>())];

    private static string Field(JsonNode embed, string name)
        => embed["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == name)!["value"]!
            .GetValue<string>();
}
