// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.IntegrationTests.Logging;
using Grimoire.Settings.Domain.Documents;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary>
///     Thread locks. Threads inherit their parent channel's permissions, and a thread lock sets no overwrite: the bot
///     deletes new messages and reactions from members without ManageMessages until the lock is lifted. The
///     <c>/Lock</c> and <c>/Unlock</c> replies are in <c>LockCommandTests</c>, and lifting at expiry in
///     <c>LockExpiryTests</c>.
/// </summary>
[Collection(TestCollections.Moderation)]
public sealed class ThreadLockTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private const string LockReason = "Thread is locked.";
    private static readonly FakeEmoji _thumbsUp = new FakeEmoji.Standard("👍");

    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>Public, private and forum threads all enforce the lock.</summary>
    [Theory]
    [InlineData("public")]
    [InlineData("private")]
    [InlineData("forum")]
    public async Task MemberMessageInALockedThread_IsDeleted(string kind)
    {
        var thread = this.Thread(kind);
        await this._bot.LockThreadAsync(thread, TimeSpan.FromMinutes(2));

        var messageId = this._bot.SendMessage(this.Guild.User1, thread, "can I still post?");

        var delete = await this._bot.Rest.WaitForRequestAsync(IsMessageDelete(thread, messageId));
        delete.AuditLogReason.ShouldBe(LockReason);
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>
    ///     The lock tells the delete log first, so the delete is logged with the bot as the deleter, and costs no
    ///     audit-log read. The fake REST doesn't send <c>MESSAGE_DELETE</c> by itself, so the test waits for the
    ///     bot's delete, then sends it. The message is saved before the delete is sent, so the row is there at once.
    /// </summary>
    [Fact]
    public async Task ADeleteByTheLock_IsLoggedWithTheBotAsTheDeleter()
    {
        await this._bot.ConfigureMessageLogAsync();
        await this._bot.SetLogChannelAsync(GuildLogType.MessageDeleted, this.Guild.ModLog);
        var thread = this.Guild.PublicThread;
        await this._bot.LockThreadAsync(thread, TimeSpan.FromMinutes(2));

        var messageId = this._bot.SendMessage(
            this.Guild.User1,
            thread,
            "posted in a locked thread"
        );
        await this._bot.Rest.WaitForRequestAsync(IsMessageDelete(thread, messageId));
        (
            await database.Rows.MessageAsync(new GuildId(this.Guild.Id), new MessageId(messageId))
        ).ShouldBeSome();
        this._bot.DeleteMessage(messageId, thread);

        var log = await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["author"]
                ?["name"]?.GetValue<string>()
                ?.StartsWith("Message deleted", StringComparison.Ordinal) == true
        );
        log["fields"]!
            .AsArray()
            .ShouldContain(field =>
                field!["name"]!.GetValue<string>() == "Deleted By"
                && field["value"]!
                    .GetValue<string>()
                    .EndsWith("(thread locked)", StringComparison.Ordinal)
            );
        (await database.Rows.MessageAsync(new GuildId(this.Guild.Id), new MessageId(messageId)))
            .ShouldBeSome()
            .State.ShouldBeOfType<MessageState.Deleted>()
            .By.ShouldBeSome()
            .ShouldBe(new ModeratorId(this.Guild.Bot.Id));
        this._bot.Rest.Requests.ShouldNotContain(request =>
            request.Path.Contains("audit-logs", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task MemberReactionInALockedThread_IsRemoved()
    {
        var messageId = this._bot.SendMessage(
            this.Guild.Moderator,
            this.Guild.PublicThread,
            "the thread is locked"
        );
        await this._bot.SettleAsync();
        await this._bot.LockThreadAsync(this.Guild.PublicThread, TimeSpan.FromMinutes(2));

        this._bot.AddReaction(this.Guild.User1, this.Guild.PublicThread, messageId, _thumbsUp);

        var removal = await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Delete
            && request.Path
                == $"channels/{this.Guild.PublicThread.Id}/messages/{messageId}/reactions/👍/{this.Guild.User1.Id}"
        );
        removal.AuditLogReason.ShouldBe(LockReason);
    }

    /// <summary>The lock announces the reactions it removes, so the reaction removal log doesn't post them.</summary>
    [Fact]
    public async Task AReactionTheLockRemoves_IsNotPostedAsAQuickRemoval()
    {
        await this._bot.ConfigureMessageLogAsync();
        await this._bot.SetLogChannelAsync(GuildLogType.ReactionRemoved, this.Guild.ModLog);
        var messageId = this._bot.SendMessage(
            this.Guild.Moderator,
            this.Guild.PublicThread,
            "the thread is locked"
        );
        await this._bot.SettleAsync();
        await this._bot.LockThreadAsync(this.Guild.PublicThread, TimeSpan.FromMinutes(2));

        this._bot.AddReaction(this.Guild.User1, this.Guild.PublicThread, messageId, _thumbsUp);
        await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Delete
            && request.Path
                == $"channels/{this.Guild.PublicThread.Id}/messages/{messageId}/reactions/👍/{this.Guild.User1.Id}"
        );
        await this._bot.SettleAsync();
        this._bot.RemoveReaction(this.Guild.User1, this.Guild.PublicThread, messageId, _thumbsUp);

        (
            await this._bot.SentAfterSettlingAsync(request =>
                this._bot.IsModLogPost(request)
                && request
                    .Json?["embeds"]?[0]?["author"]?["name"]?.ToString()
                    .Contains("Reaction removed", StringComparison.Ordinal) == true
            )
        ).ShouldBeFalse();
        (await database.Rows.ReactionsAsync(messageId))
            .ShouldHaveSingleItem()
            .State.ShouldBeOfType<ReactionState.Removed>();
    }

    /// <summary>Members with ManageMessages, whether from a role or Administrator, are not affected.</summary>
    [Theory]
    [InlineData("mod")]
    [InlineData("admin")]
    public async Task StaffMessagesAndReactions_StayInALockedThread(string who)
    {
        var staff = who == "mod" ? this.Guild.Moderator : this.Guild.Admin;
        var thread = this.Guild.PublicThread;
        await this._bot.LockThreadAsync(thread, TimeSpan.FromMinutes(2));

        var messageId = this._bot.SendMessage(staff, thread, "staff message");
        this._bot.AddReaction(staff, thread, messageId, _thumbsUp);

        (await this.AnythingDeletedAsync(thread)).ShouldBeFalse();
    }

    /// <summary>The bot's own messages stay: its role has Administrator.</summary>
    [Fact]
    public async Task BotsOwnMessage_StaysInALockedThread()
    {
        var thread = this.Guild.PublicThread;
        await this._bot.LockThreadAsync(thread, TimeSpan.FromMinutes(2));

        this._bot.SendMessage(this.Guild.Bot, thread, "a command reply");

        (await this.AnythingDeletedAsync(thread)).ShouldBeFalse();
    }

    /// <summary>A member's text command in a locked thread is deleted by the lock and gets no answer.</summary>
    [Fact]
    public async Task AMembersTextCommand_InALockedThread_IsNotAnswered()
    {
        var thread = await this.LevelCommandsInAsync();
        await this._bot.LockThreadAsync(thread, TimeSpan.FromMinutes(2));

        var messageId = this._bot.SendMessage(this.Guild.User1, thread, "!level");

        await this._bot.Rest.WaitForRequestAsync(IsMessageDelete(thread, messageId));
        (await this._bot.SentAfterSettlingAsync(IsPostIn(thread))).ShouldBeFalse();
    }

    /// <summary>A moderator's text command in a locked thread is answered there.</summary>
    [Fact]
    public async Task AModeratorsTextCommand_InALockedThread_IsAnswered()
    {
        var thread = await this.LevelCommandsInAsync();
        await this._bot.LockThreadAsync(thread, TimeSpan.FromMinutes(2));

        this._bot.SendMessage(this.Guild.Moderator, thread, "!level");

        await this._bot.Rest.WaitForRequestAsync(IsPostIn(thread));
    }

    /// <summary>A member's slash command in a locked thread replies privately, where it would reply publicly.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task AMembersSlashCommand_InALockedThread_RepliesPrivately(
        bool locked,
        bool ephemeral
    )
    {
        var thread = await this.LevelCommandsInAsync();
        if (locked)
            await this._bot.LockThreadAsync(thread, TimeSpan.FromMinutes(2));

        var reply = await this._bot.RunSlashCommandAndWaitAsync(thread, "level", this.Guild.User1);

        reply.IsEphemeral.ShouldBe(ephemeral);
    }

    /// <summary>Leveling on, with the public thread as the user command channel, where <c>level</c> answers publicly.</summary>
    private async Task<FakeChannel> LevelCommandsInAsync()
    {
        var thread = this.Guild.PublicThread;
        await this._bot.SetModuleAsync(Module.Leveling, true);
        await this._bot.UpdateSettingAsync<GeneralConfig>(general =>
            general with
            {
                UserCommandChannel = new ChannelId(thread.Id),
            }
        );
        return thread;
    }

    [Fact]
    public async Task MemberMessageInAThreadThatIsNotLocked_Stays()
    {
        var thread = this.Guild.PublicThread;

        this._bot.SendMessage(this.Guild.User1, thread, "normal message");

        (await this.AnythingDeletedAsync(thread)).ShouldBeFalse();
    }

    /// <summary>
    ///     An unlock lifts the lock, and locking again restores it, through the index every writer updates.
    /// </summary>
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
        await this._bot.Rest.WaitForRequestAsync(IsMessageDelete(thread, messageId));
    }

    [Fact]
    public async Task WithModerationDisabled_MessagesInALockedThreadStay()
    {
        var thread = this.Guild.PublicThread;
        await this._bot.LockThreadAsync(thread, TimeSpan.FromMinutes(2));
        await this._bot.SetModuleAsync(Module.Moderation, false);

        this._bot.SendMessage(this.Guild.User1, thread, "module is off");

        (await this.AnythingDeletedAsync(thread)).ShouldBeFalse();
    }

    private FakeChannel Thread(string kind) =>
        kind switch
        {
            "public" => this.Guild.PublicThread,
            "private" => this.Guild.PrivateThread,
            "forum" => this.Guild.ForumPost,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };

    private static Func<RecordedRequest, bool> IsMessageDelete(
        FakeChannel thread,
        ulong messageId
    ) =>
        request =>
            request.Method == HttpMethod.Delete
            && request.Path == $"channels/{thread.Id}/messages/{FakeUser.Snowflake(messageId)}";

    private static Func<RecordedRequest, bool> IsPostIn(FakeChannel thread) =>
        request =>
            request.Method == HttpMethod.Post && request.Path == $"channels/{thread.Id}/messages";

    /// <summary>Whether the bot deletes anything in the thread, watched over a window.</summary>
    private Task<bool> AnythingDeletedAsync(FakeChannel thread) =>
        this._bot.SentAfterSettlingAsync(request =>
            request.Method == HttpMethod.Delete
            && request.Path.StartsWith($"channels/{thread.Id}/messages/", StringComparison.Ordinal)
        );
}
