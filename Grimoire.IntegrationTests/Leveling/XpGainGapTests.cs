// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.Features.Leveling;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;

namespace Grimoire.IntegrationTests.Leveling;

/// <summary>
///     <c>GainUserXp</c> cases that <see cref="GainXpTests" /> doesn't cover: timeouts ending, reply and system
///     messages, several levels at once, the leveling log off, separate members and guilds, webhooks, and ignored
///     channels with threads or categories. An ended timeout is simulated by seeding or backdating the newest row.
/// </summary>
[Collection(TestCollections.Leveling)]
public sealed class XpGainGapTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(this.Guild.Id);
    private ModeratorId Owner => new(this.Guild.Owner.Id);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        await this.StartAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>Starts the bot, or restarts it on the same database, with the leveling log at <c>#modlog</c>.</summary>
    private async Task StartAsync(
        bool secondGuild = false,
        Action<FakeGuild>? configureGuild = null
    )
    {
        if (this._bot is not null)
            await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(
            database,
            configureGuild,
            secondGuild: secondGuild
        );
        await this._bot.ConfigureModerationAsync();
        await this._bot.SetModuleAsync(Module.Leveling, true);
        await this._bot.SetLogChannelAsync(GuildLogType.Leveling, this.Guild.LevelLog);
        await this._bot.SetLogChannelAsync(GuildLogType.LevelRewards, this.Guild.LevelLog);
    }

    /// <summary>A reply counts like an ordinary message.</summary>
    [Fact]
    public async Task AReply_EarnsXp()
    {
        var original = this._bot.SendMessage(this.Guild.Moderator, this.Guild.General, "question");

        this.DispatchMessage(this.Guild.User1, this.Guild.General, "answer", 19, original);

        (await this.WaitForEarnedAsync(this.Guild.User1, 1)).Count.ShouldBe(1);
    }

    /// <summary>
    ///     A system message, such as "pinned a message" (type 6), earns nothing, and neither does running a
    ///     slash command, which isn't a message at all.
    /// </summary>
    [Fact]
    public async Task ASystemMessageOrASlashCommand_EarnsNothing()
    {
        this.DispatchMessage(this.Guild.User1, this.Guild.General, string.Empty, 6);
        await this._bot.RunSlashCommandAndWaitAsync("level", this.Guild.User1);

        (
            await this._bot.AfterSettlingAsync(() => this.EarnedAsync(this.Guild.User1))
        ).ShouldBeEmpty();

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "hello");
        (await this.WaitForEarnedAsync(this.Guild.User1, 1)).Count.ShouldBe(1);
    }

    /// <summary>
    ///     Without PluralKit lookups, the proxied copy posted by a webhook, which has no member, earns nothing. The
    ///     member's own message earns once.
    /// </summary>
    [Fact]
    public async Task AWebhookCopyOfAMessage_EarnsNothing_TheOriginalEarnsOnce()
    {
        var proxy = new FakeUser(1_100_000_000_000_009_001, "proxied member");

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "hello from my system");
        this._bot.SendMessage(proxy, this.Guild.General, "hello from my system");

        (await this.WaitForEarnedAsync(this.Guild.User1, 1)).Count.ShouldBe(1);
        (await this._bot.AfterSettlingAsync(() => this.EarnedAsync(proxy))).ShouldBeEmpty();
    }

    /// <summary>One message that jumps from level 1 to level 5 posts one level-up, for level 5 only.</summary>
    [Fact]
    public async Task JumpingSeveralLevels_PostsOneLevelUp_ForTheNewLevel()
    {
        await this.SetAmountAsync(100);

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "big jump");

        await this._bot.WaitForLevelLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{this.Guild.User1.Mention} has leveled to level 5."
        );
        await this._bot.SettleAsync();
        this.LevelUpPosts().Count().ShouldBe(1);
        (await this.WaitForEarnedAsync(this.Guild.User1, 1))
            .ShouldHaveSingleItem()
            .Xp.ShouldBe(100);
    }

    /// <summary>With the leveling log off, a level-up is posted nowhere, and the XP is still saved.</summary>
    [Fact]
    public async Task WithTheLevelingLogOff_ALevelUpIsPostedNowhere_ButTheXpIsSaved()
    {
        await this._bot.SetLogChannelAsync(GuildLogType.Leveling, null);
        await this.SetAmountAsync(15);

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "level me");

        (await this.WaitForEarnedAsync(this.Guild.User1, 1)).Count.ShouldBe(1);
        (
            await this._bot.SentAfterSettlingAsync(request =>
                request.Method == HttpMethod.Post
                && request.Body?.Contains("has leveled", StringComparison.Ordinal) == true
            )
        ).ShouldBeFalse();
    }

    /// <summary>Two members earn separately: one member's timeout doesn't hold back the other.</summary>
    [Fact]
    public async Task TwoMembers_EachEarnTheirOwnXp()
    {
        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "me");
        (await this.WaitForEarnedAsync(this.Guild.User1, 1)).Count.ShouldBe(1);

        this._bot.SendMessage(this.Guild.Moderator, this.Guild.General, "me too");

        (await this.WaitForEarnedAsync(this.Guild.Moderator, 1)).Count.ShouldBe(1);
    }

    /// <summary>
    ///     XP is kept per guild. A member still in their timeout in one guild earns in another, and the first
    ///     guild's total doesn't change.
    /// </summary>
    [Fact]
    public async Task XpInOneGuild_IsSeparateFromAnother()
    {
        await this.StartAsync(true);
        var second = this._bot.SecondGuild!;
        await this._bot.SetModuleAsync(Module.Leveling, true, second);

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "in A");
        await this.WaitForEarnedAsync(this.Guild.User1, 1);
        this._bot.SendMessage(second.User1, second.General, "in B");

        (await this.WaitForEarnedAsync(second.User1, 1, new GuildId(second.Id))).Count.ShouldBe(1);
        (await this._bot.AfterSettlingAsync(() => this.EarnedAsync(this.Guild.User1)))
            .Sum(xp => xp.Xp)
            .ShouldBe(XpGainAmount.Default.Value);
    }

    /// <summary>A thread under an ignored channel is ignored too.</summary>
    [Fact]
    public async Task AThreadUnderAnIgnoredChannel_EarnsNothing()
    {
        await this.IgnoreChannelAsync(this.Guild.General);

        this._bot.SendMessage(this.Guild.User1, this.Guild.PublicThread, "in the thread");

        (
            await this._bot.AfterSettlingAsync(() => this.EarnedAsync(this.Guild.User1))
        ).ShouldBeEmpty();
    }

    /// <summary>
    ///     A Never earn rule on a category covers every channel in it: a message in one of its channels earns nothing,
    ///     while a channel outside it still earns.
    /// </summary>
    [Fact]
    public async Task AChannelInAnIgnoredCategory_EarnsNothing()
    {
        await this.StartAsync(configureGuild: guild =>
            guild.SetParent(guild.Announcements, guild.Category)
        );

        await this._bot.XpChannelRuleAsync(this.Guild.Admin, "never", this.Guild.Category);

        this._bot.SendMessage(this.Guild.User1, this.Guild.Announcements, "inside");
        (
            await this._bot.AfterSettlingAsync(() => this.EarnedAsync(this.Guild.User1))
        ).ShouldBeEmpty();
        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "outside");
        (await this.WaitForEarnedAsync(this.Guild.User1, 1)).Count.ShouldBe(1);
    }

    /// <summary>
    ///     Sends a <c>MESSAGE_CREATE</c> of a given Discord message type, such as 19 (reply) or 6 (pinned message),
    ///     optionally replying to <paramref name="replyTo" />.
    /// </summary>
    private void DispatchMessage(
        FakeUser author,
        FakeChannel channel,
        string content,
        int type,
        ulong? replyTo = null
    ) =>
        this._bot.Gateway.Dispatch(
            "MESSAGE_CREATE",
            new JsonObject
            {
                ["id"] = FakeUser.Snowflake(this._bot.NextSnowflake()),
                ["channel_id"] = FakeUser.Snowflake(channel.Id),
                ["guild_id"] = FakeUser.Snowflake(this.Guild.Id),
                ["author"] = author.ToJson(),
                ["member"] = FakeGuild.MemberJson(this.Guild.GetMember(author), false),
                ["content"] = content,
                ["timestamp"] = DateTimeOffset.UtcNow.ToString("O"),
                ["edited_timestamp"] = null,
                ["tts"] = false,
                ["mention_everyone"] = false,
                ["mentions"] = new JsonArray(),
                ["mention_roles"] = new JsonArray(),
                ["attachments"] = new JsonArray(),
                ["embeds"] = new JsonArray(),
                ["components"] = new JsonArray(),
                ["pinned"] = false,
                ["type"] = type,
                ["flags"] = 0,
                ["message_reference"] = replyTo is { } id
                    ? new JsonObject
                    {
                        ["message_id"] = FakeUser.Snowflake(id),
                        ["channel_id"] = FakeUser.Snowflake(channel.Id),
                        ["guild_id"] = FakeUser.Snowflake(this.Guild.Id),
                    }
                    : null,
            }
        );

    private IEnumerable<RecordedRequest> LevelUpPosts() =>
        this._bot.Rest.Requests.Where(request =>
            this._bot.IsLevelLogPost(request)
            && request.Body?.Contains("has leveled", StringComparison.Ordinal) == true
        );

    private Task SetAmountAsync(int amount) =>
        this._bot.SetLevelSettingAsync(LevelSettings.Amount, amount);

    private async Task IgnoreChannelAsync(FakeChannel channel) =>
        await this._bot.IgnoreXpAsync(new XpTarget.Channel(new ChannelId(channel.Id)));

    private Task<List<LevelingRows.StoredXp>> WaitForEarnedAsync(
        FakeUser user,
        int count,
        GuildId? guildId = null
    ) =>
        GrimoireTestBot.EventuallyAsync(
            () => this.EarnedAsync(user, guildId),
            earned => earned.Count >= count
        );

    private async Task<List<LevelingRows.StoredXp>> EarnedAsync(
        FakeUser user,
        GuildId? guildId = null
    )
    {
        var guild = guildId ?? this.GuildId;
        return
        [
            .. await database.Rows.EntriesAsync(guild, new UserId(user.Id), XpSql.Types.Earned),
        ];
    }
}
