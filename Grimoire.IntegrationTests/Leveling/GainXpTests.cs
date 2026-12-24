// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Leveling;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;

namespace Grimoire.IntegrationTests.Leveling;

/// <summary>
///     <c>GainUserXp</c>. A member's message earns XP once per timeout period, unless the member, one of
///     their roles or the channel is ignored. Crossing a level posts to the leveling log, and reaching a reward's level
///     grants its role, DMs its message and logs it. The leveling log points at <c>#modlog</c>. With the default
///     scaling base of 15, the first level-up is at 15 XP.
/// </summary>
[Collection(TestCollections.Leveling)]
public sealed class GainXpTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(this.Guild.Id);
    private ModeratorId Owner => new(this.Guild.Owner.Id);

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        await this.StartAsync();
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>Starts the bot, or restarts it on the same database for a test that needs a different guild.</summary>
    private async Task StartAsync(Action<FakeGuild>? configureGuild = null)
    {
        if (this._bot is not null)
            await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(database, configureGuild);
        await this._bot.ConfigureModerationAsync();
        await this._bot.SetModuleAsync(Module.Leveling, true);
        await this._bot.SetLogChannelAsync(GuildLogType.Leveling, this.Guild.LevelLog);
        await this._bot.SetLogChannelAsync(GuildLogType.LevelRewards, this.Guild.LevelLog);
    }

    /// <summary>A message earns the configured amount, with a timeout that ends one timeout period later.</summary>
    [Fact]
    public async Task AMessage_EarnsXp_WithATimeout()
    {
        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "hello");

        var earned = (await this.WaitForEarnedAsync(this.Guild.User1, 1)).ShouldHaveSingleItem();
        earned.Xp.ShouldBe(XpGainAmount.Default.Value);
        earned.At.ShouldBe(DateTimeOffset.UtcNow, TimeSpan.FromSeconds(30));
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    [Fact]
    public async Task ASecondMessage_DuringTheTimeout_EarnsNothing()
    {
        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "one");
        await this.WaitForEarnedAsync(this.Guild.User1, 1);

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "two");

        (
            await this._bot.AfterSettlingAsync(() => this.EarnedAsync(this.Guild.User1))
        ).Count.ShouldBe(1);
    }

    /// <summary>Messages from bots, from ignored members, roles and channels, and with the module off, earn nothing.</summary>
    [Theory]
    [InlineData("bot")]
    [InlineData("ignored member")]
    [InlineData("ignored role")]
    [InlineData("ignored channel")]
    [InlineData("module off")]
    public async Task Messages_ThatShouldNotCount_EarnNothing(string situation)
    {
        var author = situation == "bot" ? this.Guild.Bot : this.Guild.Moderator;
        var now = DateTimeOffset.UtcNow;
        XpTarget? ignored = situation switch
        {
            "ignored member" => new XpTarget.Member(new UserId(author.Id)),
            "ignored role" => new XpTarget.Role(new RoleId(this.Guild.ModeratorRoleId)),
            "ignored channel" => new XpTarget.Channel(new ChannelId(this.Guild.General.Id)),
            _ => null,
        };
        if (ignored is not null)
            await this._bot.IgnoreXpAsync(ignored);
        if (situation == "module off")
            await this._bot.SetModuleAsync(Module.Leveling, false);

        this._bot.SendMessage(author, this.Guild.General, "hello");

        (await this._bot.AfterSettlingAsync(() => this.EarnedAsync(author))).ShouldBeEmpty();
    }

    /// <summary>An ignored channel doesn't stop XP in other channels.</summary>
    [Fact]
    public async Task AnIgnoredChannel_DoesNotAffectOtherChannels()
    {
        await this._bot.IgnoreXpAsync(new XpTarget.Channel(new ChannelId(this.Guild.ModLog.Id)));

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "hello");

        (await this.WaitForEarnedAsync(this.Guild.User1, 1)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task CrossingALevel_PostsToTheLevelingLog()
    {
        await this.SetAmountAsync(15);

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "level me");

        var embed = await this._bot.WaitForLevelLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{this.Guild.User1.Mention} has leveled to level 2."
        );
        embed["footer"]!["text"]!.GetValue<string>().ShouldBe(this.Guild.User1.Id.ToString());
    }

    [Fact]
    public async Task StayingOnALevel_PostsNothing()
    {
        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "hello");
        await this.WaitForEarnedAsync(this.Guild.User1, 1);

        (await this._bot.SentAfterSettlingAsync(this.IsLog("has leveled"))).ShouldBeFalse();
    }

    /// <summary>Reaching a reward's level grants the role, DMs the reward message, and logs it.</summary>
    [Fact]
    public async Task ReachingARewardLevel_GrantsTheRole_DmsTheMessage_AndLogsIt()
    {
        await this.SetAmountAsync(15);
        await this.AddRewardAsync(this.Guild.KickerRoleId, 2, "well done");

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "level me");

        await this._bot.WaitForLevelLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{this.Guild.User1.Mention} has earned <@&{this.Guild.KickerRoleId}>"
        );
        this.Guild.GetMember(this.Guild.User1).RoleIds.ShouldContain(this.Guild.KickerRoleId);
        var dm = await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Post
            && request.Path == $"channels/{this.Guild.User1.Id + 1000}/messages"
        );
        dm.Json!["embeds"]![0]!["description"]!.GetValue<string>().ShouldBe("well done");
    }

    /// <summary>
    ///     Only "\n" is turned into a line break. Any other backslash is kept, including Markdown escapes.
    /// </summary>
    [Fact]
    public async Task ARewardMessageWithBackslashes_IsSentAsWritten_ExceptForLineBreaks()
    {
        await this.SetAmountAsync(15);
        await this.AddRewardAsync(
            this.Guild.KickerRoleId,
            2,
            """well done \o/ \*really\* in C:\dir\nsee you"""
        );

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "level me");

        var dm = await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Post
            && request.Path == $"channels/{this.Guild.User1.Id + 1000}/messages"
        );
        dm.Json!["embeds"]![0]!["description"]!
            .GetValue<string>()
            .ShouldBe("well done \\o/ \\*really\\* in C:\\dir\nsee you");
    }

    /// <summary>A reward for a higher level isn't granted yet.</summary>
    [Fact]
    public async Task ARewardForAHigherLevel_IsNotGrantedYet()
    {
        await this.SetAmountAsync(15);
        await this.AddRewardAsync(this.Guild.KickerRoleId, 5, null);

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "level me");
        await this._bot.WaitForLevelLogEmbedAsync(e =>
            e["description"]
                ?.GetValue<string>()
                ?.EndsWith("has leveled to level 2.", StringComparison.Ordinal) == true
        );

        (await this._bot.SentAfterSettlingAsync(this.IsLog("has earned"))).ShouldBeFalse();
        this.Guild.GetMember(this.Guild.User1).RoleIds.ShouldNotContain(this.Guild.KickerRoleId);
    }

    /// <summary>A reward role above the bot's top role is reported as a setup problem.</summary>
    [Fact]
    public async Task ARewardRoleTheBotCannotGrant_IsReported()
    {
        await this.SetAmountAsync(15);
        await this.AddRewardAsync(this.Guild.HigherRoleId, 2, null);

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "level me");

        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]
                ?.GetValue<string>()
                ?.StartsWith(
                    $"I could not give these level reward roles:\n- <@&{this.Guild.HigherRoleId}> is at or above my highest role.",
                    StringComparison.Ordinal
                ) == true
        );
        this.Guild.GetMember(this.Guild.User1).RoleIds.ShouldNotContain(this.Guild.HigherRoleId);
    }

    /// <summary>When the role couldn't be granted, the log doesn't say the member earned it.</summary>
    [Fact]
    public async Task ARewardRoleTheBotCannotGrant_IsNotLoggedAsEarned()
    {
        await this.SetAmountAsync(15);
        await this.AddRewardAsync(this.Guild.HigherRoleId, 2, null);

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "level me");
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]
                ?.GetValue<string>()
                ?.StartsWith("I could not give", StringComparison.Ordinal) == true
        );

        (await this._bot.SentAfterSettlingAsync(this.IsLog("has earned"))).ShouldBeFalse();
    }

    /// <summary>
    ///     A member with a managed role, such as Server Booster, still gets their reward.
    /// </summary>
    [Fact]
    public async Task AMemberWithAManagedRole_StillEarnsTheReward()
    {
        ulong booster = 0;
        await this.StartAsync(guild =>
        {
            booster = guild.AddRole("Server Booster", managed: true);
            guild.GrantRole(guild.User1, booster);
        });
        await this.SetAmountAsync(15);
        await this.AddRewardAsync(this.Guild.KickerRoleId, 2, null);

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "level me");

        await this._bot.WaitForLevelLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{this.Guild.User1.Mention} has earned <@&{this.Guild.KickerRoleId}>"
        );
        this.Guild.GetMember(this.Guild.User1)
            .RoleIds.ShouldBe([booster, this.Guild.KickerRoleId], true);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A reward role the bot can't grant is reported, and the other rewards are still granted.</summary>
    [Fact]
    public async Task ARewardTheBotCannotGrant_DoesNotBlockTheOthers()
    {
        await this.SetAmountAsync(15);
        await this.AddRewardAsync(this.Guild.HigherRoleId, 2, null);
        await this.AddRewardAsync(this.Guild.KickerRoleId, 2, null);

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "level me");

        await this._bot.WaitForLevelLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{this.Guild.User1.Mention} has earned <@&{this.Guild.KickerRoleId}>"
        );
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]
                ?.GetValue<string>()
                ?.Contains(
                    $"I could not give these level reward roles:\n- <@&{this.Guild.HigherRoleId}> is at or above my highest role.",
                    StringComparison.Ordinal
                ) == true
        );
        this.Guild.GetMember(this.Guild.User1).RoleIds.ShouldBe([this.Guild.KickerRoleId]);
    }

    /// <summary>After a restart the in-memory cooldown is empty; the stored entry still holds the member back.</summary>
    [Fact]
    public async Task AfterARestart_TheStoredCooldownStillHolds()
    {
        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "before");
        await this.WaitForEarnedAsync(this.Guild.User1, 1);

        await this.StartAsync();
        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "after");

        (
            await this._bot.AfterSettlingAsync(() => this.EarnedAsync(this.Guild.User1))
        ).Count.ShouldBe(1);
    }

    /// <summary>With the level-up log off and the reward log on, the reward is posted and the level-up isn't.</summary>
    [Fact]
    public async Task WithTheLevelUpLogOff_RewardsAreStillPosted()
    {
        await this._bot.SetLogChannelAsync(GuildLogType.Leveling, null);
        await this.SetAmountAsync(15);
        await this.AddRewardAsync(this.Guild.KickerRoleId, 2, null);

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "level me");

        await this._bot.WaitForLevelLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{this.Guild.User1.Mention} has earned <@&{this.Guild.KickerRoleId}>"
        );
        (await this._bot.SentAfterSettlingAsync(this.IsLog("has leveled"))).ShouldBeFalse();
    }

    /// <summary>Each leveling log posts to its own channel.</summary>
    [Fact]
    public async Task TheTwoLogs_PostToTheirOwnChannels()
    {
        await this._bot.SetLogChannelAsync(GuildLogType.LevelRewards, this.Guild.General);
        await this.SetAmountAsync(15);
        await this.AddRewardAsync(this.Guild.KickerRoleId, 2, null);

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "level me");

        await this._bot.WaitForLevelLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{this.Guild.User1.Mention} has leveled to level 2."
        );
        var earned = await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Post
            && request.Path == $"channels/{this.Guild.General.Id}/messages"
            && request.Body?.Contains("has earned", StringComparison.Ordinal) == true
        );
        earned.ShouldNotBeNull();
        (await this._bot.SentAfterSettlingAsync(this.IsLog("has earned"))).ShouldBeFalse();
    }

    private Task SetAmountAsync(int amount) =>
        this._bot.SetLevelSettingAsync(LevelSettings.Amount, amount);

    private Task AddRewardAsync(ulong roleId, int level, string? message) =>
        this._bot.AddRewardAsync(roleId, level, message);

    private Task<List<LevelingRows.StoredXp>> WaitForEarnedAsync(FakeUser user, int count) =>
        GrimoireTestBot.EventuallyAsync(
            () => this.EarnedAsync(user),
            earned => earned.Count >= count
        );

    private async Task<List<LevelingRows.StoredXp>> EarnedAsync(FakeUser user) =>
        [
            .. await database.Rows.EntriesAsync(
                this.GuildId,
                new UserId(user.Id),
                XpSql.Types.Earned
            ),
        ];

    private Func<RecordedRequest, bool> IsLog(string text) =>
        request =>
            this._bot.IsLevelLogPost(request)
            && request
                .Json?["embeds"]?[0]?["description"]?.ToString()
                .Contains(text, StringComparison.Ordinal) == true;
}
