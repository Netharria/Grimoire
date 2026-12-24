// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Lock;
using Grimoire.IntegrationTests.FakeDiscord;

namespace Grimoire.IntegrationTests.Moderation;

/// <summary>
///     Lock expiry through <c>LockProcessor</c>: the smoke test, the thread announcement, a deleted channel, a
///     refusal's persisted retry, and the left-guild filter. The other cases are <c>LockProcessorTests</c>' (unit).
///     Tests run one tick on demand; expired locks are made with <c>/Lock</c> and an end moved into the past, or seeded
///     straight into the settings database, which also stands in for the bot starting after a lock's end.
/// </summary>
[Collection(TestCollections.Moderation)]
public sealed class LockExpiryTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private const ulong SendMessages = 1UL << 11;
    private const ulong TextLock = SendMessages | (1UL << 38) | (1UL << 12) | (1UL << 6);

    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(this.Guild.Id);

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>The smoke test: reverted, announced in the channel and the mod log, Expired.</summary>
    [Fact]
    public async Task ExpiredChannelLock_IsReverted_Announced_AndClosed()
    {
        await this.LockThenExpireAsync(this.Guild.General);
        this.Guild.OverwriteOf(this.Guild.General.Id, this.Guild.Id).ShouldBe((0UL, TextLock));

        await this._bot.RunEffectTickAsync<LockProcessor>();

        this.Guild.OverwriteOf(this.Guild.General.Id, this.Guild.Id).ShouldBe((0UL, 0UL));
        var expired = $"Lock on {this.Guild.General.Mention} has expired.";
        await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["description"]?.GetValue<string>() == expired
        );
        await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Post
            && request.Path == $"channels/{this.Guild.General.Id}/messages"
            && request.Json?["embeds"]?[0]?["description"]?.GetValue<string>() == expired
        );
        var unlock = await this.SingleChannelUnlockAsync();
        unlock.State.ShouldBe("Expired");
        unlock.EndedAt.ShouldNotBeNull();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>An expired thread lock is lifted and announced in the thread and the mod log.</summary>
    [Fact]
    public async Task ExpiredThreadLock_IsLifted_AndAnnounced()
    {
        var thread = this.Guild.PublicThread;
        await this.SeedExpiredThreadLockAsync(thread);

        await this._bot.RunEffectTickAsync<LockProcessor>();

        var expired = $"Lock on {thread.Mention} has expired.";
        await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["description"]?.GetValue<string>() == expired
        );
        await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Post && request.Path == $"channels/{thread.Id}/messages"
        );
        (await this.SingleThreadUnlockAsync()).State.ShouldBe("Expired");
    }

    /// <summary>A deleted channel or thread is Expired with TargetGone, and nothing is posted.</summary>
    [Theory]
    [InlineData("channel")]
    [InlineData("thread")]
    public async Task ExpiredLockOnADeletedChannel_IsClosedQuietly(string kind)
    {
        if (kind == "channel")
        {
            await this.SeedExpiredChannelLockAsync(this.Guild.Forum);
            this._bot.DeleteChannel(this.Guild.Forum);
        }
        else
        {
            await this.SeedExpiredThreadLockAsync(this.Guild.PublicThread);
            this._bot.DeleteChannel(this.Guild.PublicThread);
        }

        await this._bot.SettleAsync();

        await this._bot.RunEffectTickAsync<LockProcessor>();

        var ended =
            kind == "channel"
                ? (await database.Rows.ChannelLockRows())
                    .Map(row => (row.State, row.LastFailure))
                    .ShouldHaveSingleItem()
                : (await database.Rows.ThreadLockRows())
                    .Map(row => (row.State, row.LastFailure))
                    .ShouldHaveSingleItem();
        ended.ShouldBe(("Expired", "TargetGone"));
        (await this._bot.SentAfterSettlingAsync(this._bot.IsModLogPost)).ShouldBeFalse();
    }

    /// <summary>
    ///     Without Manage Roles the restore is refused: a guild issue, and the try recorded on the row, so a second tick
    ///     before its next try sends nothing. The give-up after the third try is unit-tested.
    /// </summary>
    [Fact]
    public async Task ExpiredLock_ThatCannotBeReverted_ReportsAnIssue_AndBacksOffOnTheRow()
    {
        await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, guild =>
        {
            guild.BotPermissions =
                FakeGuild.ViewChannelPermission
                | FakeGuild.SendMessagesPermission
                | FakeGuild.EmbedLinksPermission
                | FakeGuild.ManageChannelsPermission;
            guild.SetOverwrite(guild.General.Id, guild.Id, 0, 0, TextLock);
        });
        await this._bot.ConfigureModerationAsync();
        await this.SeedExpiredChannelLockAsync(this.Guild.General, setOverwrite: false);

        await this._bot.RunEffectTickAsync<LockProcessor>();

        await this._bot.WaitForModLogEmbedAsync(embed =>
            embed["description"]
                ?.GetValue<string>()
                ?.Contains(this.Guild.General.Mention, StringComparison.Ordinal) == true
        );
        this.Guild.OverwriteOf(this.Guild.General.Id, this.Guild.Id).ShouldBe((0UL, TextLock));
        var row = await this.SingleChannelUnlockAsync();
        (row.State, row.Attempts, row.LastFailure).ShouldBe(("Active", 1, "Refused"));
        row.NextAttemptAt.ShouldNotBeNull()
            .ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddSeconds(30));

        var puts = this.OverwritePuts();
        await this._bot.RunEffectTickAsync<LockProcessor>();
        this.OverwritePuts().ShouldBe(puts);
    }

    /// <summary>A lock in a guild the bot isn't in is kept, and Discord isn't asked about it.</summary>
    [Fact]
    public async Task ExpiredLock_InAGuildTheBotLeft_IsKept()
    {
        await this.SeedExpiredChannelLockAsync(
            this.Guild.General,
            guildId: new GuildId(1_100_000_000_000_000_999),
            setOverwrite: false
        );
        await this._bot.SettleAsync();
        var requestsBefore = this._bot.Rest.Requests.Count;

        await this._bot.RunEffectTickAsync<LockProcessor>();

        this._bot.Rest.Requests.Count.ShouldBe(requestsBefore);
        (await database.Rows.ChannelLockRows()).ShouldAllBe(row => row.State == "Active");
    }

    /// <summary>
    ///     A lock in a server the bot left expires at its end with BotRemoved once Discord says the server is gone. Moved
    ///     back to the bot's server, as if it were invited back while the channel is still locked, <c>/Unlock</c> restores
    ///     the overwrite the lock saved.
    /// </summary>
    [Fact]
    public async Task ALockThatEndedWhileTheBotWasAway_ExpiresWithBotRemoved_AndUnlockRestoresTheSavedOverwrite()
    {
        var away = new GuildId(1_100_000_000_000_000_999);
        await this.SeedExpiredChannelLockAsync(this.Guild.General, SendMessages, away);
        this.Guild.SetOverwrite(this.Guild.General.Id, this.Guild.Id, 0, 0, TextLock);
        this._bot.Gateway.Dispatch("CHANNEL_UPDATE", this.Guild.ChannelJson(this.Guild.General));
        await this._bot.SettleAsync();

        await this._bot.RunEffectTickAsync<StrandedItemsService>();

        var row = await this.SingleChannelUnlockAsync();
        (row.State, row.LastFailure, row.EndedAt).ShouldBe(("Expired", "BotRemoved", row.EndTime));
        this.Guild.OverwriteOf(this.Guild.General.Id, this.Guild.Id).ShouldBe((0UL, TextLock));

        await database.Rows.Execute(ModerationRows.MoveChannelLocks(this.GuildId));
        await this._bot.RunSlashCommandAndWaitAsync(
            this.Guild.General,
            "unlock",
            this.Guild.Moderator,
            SlashOption.Channel("channel", this.Guild.General)
        );

        this.Guild.OverwriteOf(this.Guild.General.Id, this.Guild.Id).ShouldBe((SendMessages, 0UL));
        (await this.SingleChannelUnlockAsync()).State.ShouldBe("Expired");
    }

    private int OverwritePuts() =>
        this._bot.Rest.Requests.Count(request =>
            request.Method == HttpMethod.Put
            && request.Path.Contains("/permissions/", StringComparison.Ordinal)
        );

    /// <summary>Locks through the command, then moves the end time into the past so the next tick lifts it.</summary>
    private async Task<FakeReply> LockThenExpireAsync(FakeChannel channel)
    {
        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            channel,
            "lock",
            this.Guild.Moderator,
            SlashOption.String("duration", "1m")
        );
        var past = DateTimeOffset.UtcNow.AddSeconds(-1);
        await database.Rows.Execute(ModerationRows.EndLocksAt(new ChannelId(channel.Id), past));
        return reply;
    }

    /// <summary>
    ///     Writes an expired channel lock straight to the settings database, as if the bot was down when it ended. The
    ///     overwrite is set to its locked state unless the test wants it missing.
    /// </summary>
    private async Task SeedExpiredChannelLockAsync(
        FakeChannel channel,
        ulong previouslyAllowed = 0,
        GuildId? guildId = null,
        bool setOverwrite = true
    )
    {
        await database.Rows.SeedActiveChannelLockAsync(
            guildId ?? this.GuildId,
            new ChannelId(channel.Id),
            new ModeratorId(this.Guild.Moderator.Id),
            DateTimeOffset.UtcNow.AddMinutes(-10),
            9,
            previouslyAllowed
        );

        if (!setOverwrite)
            return;
        this.Guild.SetOverwrite(channel.Id, this.Guild.Id, 0, 0, TextLock);
        this._bot.Gateway.Dispatch("CHANNEL_UPDATE", this.Guild.ChannelJson(channel));
        await this._bot.SettleAsync();
    }

    private async Task SeedExpiredThreadLockAsync(FakeChannel thread)
    {
        await database.Rows.SeedThreadLockAsync(
            this.GuildId,
            new ChannelId(thread.Id),
            new ModeratorId(this.Guild.Moderator.Id),
            DateTimeOffset.UtcNow.AddMinutes(-10),
            9
        );
    }

    /// <summary>The one channel lock row, in whatever state.</summary>
    private async Task<LockSql.ChannelLockRecord> SingleChannelUnlockAsync() =>
        (await database.Rows.ChannelLockRows()).ShouldHaveSingleItem();

    private async Task<LockSql.ThreadLockRecord> SingleThreadUnlockAsync() =>
        (await database.Rows.ThreadLockRows()).ShouldHaveSingleItem();
}
