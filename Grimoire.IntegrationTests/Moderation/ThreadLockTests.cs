// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Enums;
using Grimoire.Settings.Services;
using Microsoft.Extensions.DependencyInjection;
using Grimoire.IntegrationTests.FakeDiscord;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary>
///     Thread locks, cases MOD-159 to MOD-168 in <c>docs/testing/02-moderation-actions.md</c>. Threads inherit their
///     parent channel's permissions, so a lock can't use permission overwrites. Instead the bot deletes new messages
///     and reactions from members without ManageMessages until the lock is lifted. The <c>/Lock</c> and
///     <c>/Unlock</c> replies are covered in backlog item A-10, and lifting at expiry in A-11.
/// </summary>
[Collection("Test collection")]
public sealed class ThreadLockTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private const string LockReason = "Thread is locked.";
    private static readonly TimeSpan NothingHappensWindow = TimeSpan.FromSeconds(2);
    private static readonly FakeEmoji ThumbsUp = new FakeEmoji.Standard("👍");

    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>MOD-159, MOD-165 and MOD-166: public, private and forum threads all enforce the lock.</summary>
    [Theory]
    [InlineData("public")]
    [InlineData("private")]
    [InlineData("forum")]
    public async Task MemberMessageInALockedThread_IsDeleted(string kind)
    {
        var thread = this.Thread(kind);
        await this._bot.LockThreadAsync(thread, TimeSpan.FromMinutes(2));

        var messageId = this._bot.SendMessage(this.Guild.User1, thread, "can I still post?");

        var delete = await this._bot.Rest.WaitForRequestAsync(this.IsMessageDelete(thread, messageId));
        delete.AuditLogReason.ShouldBe(LockReason);
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>
    ///     Q15 (spec 3.5, section 2.6): the lock tells the delete log first, so the delete is logged with the bot as the
    ///     deleter, and costs no audit-log read. The fake REST doesn't send <c>MESSAGE_DELETE</c> by itself, so the test
    ///     waits for the bot's delete and the saved row, then sends it.
    /// </summary>
    [Fact]
    public async Task ADeleteByTheLock_IsLoggedWithTheBotAsTheDeleter()
    {
        await this._bot.ConfigureMessageLogAsync();
        (await this._bot.Services.GetRequiredService<SettingsModule>().SetLogChannelSetting(GuildLogType.MessageDeleted,
            new GuildId(this.Guild.Id), new ModeratorId(this.Guild.Owner.Id), new ChannelId(this.Guild.ModLog.Id),
            TestContext.Current.CancellationToken)).ShouldBeSetOrUnchanged();
        var thread = this.Guild.PublicThread;
        await this._bot.LockThreadAsync(thread, TimeSpan.FromMinutes(2));

        var messageId = this._bot.SendMessage(this.Guild.User1, thread, "posted in a locked thread");
        await this._bot.Rest.WaitForRequestAsync(this.IsMessageDelete(thread, messageId));
        (await GrimoireTestBot.EventuallyAsync(async () =>
        {
            await using var dbContext = database.CreateDbContext();
            return await dbContext.Messages.AnyAsync(message => message.Id == new MessageId(messageId),
                TestContext.Current.CancellationToken);
        }, saved => saved)).ShouldBeTrue();
        this._bot.DeleteMessage(messageId, thread);

        var log = await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["author"]?["name"]?.GetValue<string>()?.StartsWith("Message deleted", StringComparison.Ordinal) == true);
        log["fields"]!.AsArray().ShouldContain(field => field!["name"]!.GetValue<string>() == "Deleted By"
                                                        && field["value"]!.GetValue<string>().EndsWith("(thread locked)", StringComparison.Ordinal));
        await using (var dbContext = database.CreateDbContext())
            (await dbContext.MessageHistory.OfType<MessageDeletedByModeratorEntry>()
                    .SingleAsync(entry => entry.MessageId == new MessageId(messageId), TestContext.Current.CancellationToken))
                .ModeratorId.ShouldBe(new ModeratorId(this.Guild.Bot.Id));
        this._bot.Rest.Requests.ShouldNotContain(request => request.Path.Contains("audit-logs", StringComparison.Ordinal));
    }

    /// <summary>MOD-160.</summary>
    [Fact]
    public async Task MemberReactionInALockedThread_IsRemoved()
    {
        // A message the fake knows: the live removal looks the message up first, as DSharpPlus removes a reaction
        // only through it (spec 3.5, section 11). A moderator's post stays in a locked thread.
        var messageId = this._bot.SendMessage(this.Guild.Moderator, this.Guild.PublicThread, "the thread is locked");
        await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);
        await this._bot.LockThreadAsync(this.Guild.PublicThread, TimeSpan.FromMinutes(2));

        this._bot.AddReaction(this.Guild.User1, this.Guild.PublicThread, messageId, ThumbsUp);

        var removal = await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Delete
            && request.Path == $"channels/{this.Guild.PublicThread.Id}/messages/{messageId}/reactions/👍/{this.Guild.User1.Id}");
        removal.AuditLogReason.ShouldBe(LockReason);
    }

    /// <summary>MOD-161: members with ManageMessages, whether from a role or Administrator, are not affected.</summary>
    [Theory]
    [InlineData("mod")]
    [InlineData("admin")]
    public async Task StaffMessagesAndReactions_StayInALockedThread(string who)
    {
        var staff = who == "mod" ? this.Guild.Moderator : this.Guild.Admin;
        var thread = this.Guild.PublicThread;
        await this._bot.LockThreadAsync(thread, TimeSpan.FromMinutes(2));

        var messageId = this._bot.SendMessage(staff, thread, "staff message");
        this._bot.AddReaction(staff, thread, messageId, ThumbsUp);

        (await this.AnythingDeletedAsync(thread)).ShouldBeFalse();
    }

    /// <summary>MOD-162: the bot's own messages stay, because its role has Administrator.</summary>
    [Fact]
    public async Task BotsOwnMessage_StaysInALockedThread()
    {
        var thread = this.Guild.PublicThread;
        await this._bot.LockThreadAsync(thread, TimeSpan.FromMinutes(2));

        this._bot.SendMessage(this.Guild.Bot, thread, "a command reply");

        (await this.AnythingDeletedAsync(thread)).ShouldBeFalse();
    }

    [Fact]
    public async Task MemberMessageInAThreadThatIsNotLocked_Stays()
    {
        var thread = this.Guild.PublicThread;

        this._bot.SendMessage(this.Guild.User1, thread, "normal message");

        (await this.AnythingDeletedAsync(thread)).ShouldBeFalse();
    }

    /// <summary>
    ///     MOD-163 and MOD-167: an unlock lifts the lock, and locking again restores it, through the index every writer
    ///     updates (spec 3.5, section 3.6).
    /// </summary>
    /// <remarks>Cases: XC-99.</remarks>
    [Fact]
    public async Task UnlockingLiftsTheLock_AndLockingAgainRestoresIt()
    {
        var thread = this.Guild.PublicThread;
        await this._bot.LockThreadAsync(thread, TimeSpan.FromMinutes(2));
        await this._bot.UnlockThreadAsync(thread);

        this._bot.SendMessage(this.Guild.User1, thread, "unlocked now");
        (await this.AnythingDeletedAsync(thread)).ShouldBeFalse("the thread was unlocked");

        await this._bot.LockThreadAsync(thread, TimeSpan.FromMinutes(5));
        var messageId = this._bot.SendMessage(this.Guild.User1, thread, "locked again");
        await this._bot.Rest.WaitForRequestAsync(this.IsMessageDelete(thread, messageId));
    }

    /// <summary>MOD-168.</summary>
    /// <remarks>Cases: XC-81.</remarks>
    [Fact]
    public async Task WithModerationDisabled_MessagesInALockedThreadStay()
    {
        var thread = this.Guild.PublicThread;
        await this._bot.LockThreadAsync(thread, TimeSpan.FromMinutes(2));
        await this._bot.SetModuleAsync(Module.Moderation, false);

        this._bot.SendMessage(this.Guild.User1, thread, "module is off");

        (await this.AnythingDeletedAsync(thread)).ShouldBeFalse();
    }

    private FakeChannel Thread(string kind) => kind switch
    {
        "public" => this.Guild.PublicThread,
        "private" => this.Guild.PrivateThread,
        "forum" => this.Guild.ForumPost,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    private Func<RecordedRequest, bool> IsMessageDelete(FakeChannel thread, ulong messageId)
        => request => request.Method == HttpMethod.Delete
                      && request.Path == $"channels/{thread.Id}/messages/{FakeUser.Snowflake(messageId)}";

    /// <summary>Handlers run in the background, so absence is checked over a window.</summary>
    private Task<bool> AnythingDeletedAsync(FakeChannel thread)
        => this._bot.Rest.ReceivesRequestWithinAsync(request =>
                request.Method == HttpMethod.Delete
                && request.Path.StartsWith($"channels/{thread.Id}/messages/", StringComparison.Ordinal),
            NothingHappensWindow);
}
