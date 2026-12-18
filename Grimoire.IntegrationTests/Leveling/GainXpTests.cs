// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.IntegrationTests.Database.SettingsLayer;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;
using Microsoft.Extensions.DependencyInjection;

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
    private SettingsModule Settings => this._bot.Services.GetRequiredService<SettingsModule>();
    private GuildId GuildId => new(Guild.Id);
    private ModeratorId Owner => new(Guild.Owner.Id);

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        await StartAsync();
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
        (await Settings.SetLogChannelSetting(GuildLogType.Leveling, GuildId, Owner,
            new ChannelId(Guild.LevelLog.Id))).ShouldBeSetOrUnchanged();
        (await Settings.SetLogChannelSetting(GuildLogType.LevelRewards, GuildId, Owner,
            new ChannelId(Guild.LevelLog.Id))).ShouldBeSetOrUnchanged();
    }

    /// <summary>A message earns the configured amount, with a timeout that ends one timeout period later.</summary>
    [Fact]
    public async Task AMessage_EarnsXp_WithATimeout()
    {
        this._bot.SendMessage(Guild.User1, Guild.General, "hello");

        var earned = (await WaitForEarnedAsync(Guild.User1, 1)).ShouldHaveSingleItem();
        earned.Xp.Value.ShouldBe(XpGainAmount.Default.Value);
        earned.At.ShouldBe(DateTimeOffset.UtcNow, TimeSpan.FromSeconds(30));
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    [Fact]
    public async Task ASecondMessage_DuringTheTimeout_EarnsNothing()
    {
        this._bot.SendMessage(Guild.User1, Guild.General, "one");
        await WaitForEarnedAsync(Guild.User1, 1);

        this._bot.SendMessage(Guild.User1, Guild.General, "two");

        (await this._bot.AfterSettlingAsync(() => EarnedAsync(Guild.User1))).Count.ShouldBe(1);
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
        var author = situation == "bot" ? Guild.Bot : Guild.Moderator;
        var now = DateTimeOffset.UtcNow;
        XpTarget? ignored = situation switch
        {
            "ignored member" => new XpTarget.Member(new UserId(author.Id)),
            "ignored role" => new XpTarget.Role(new RoleId(Guild.ModeratorRoleId)),
            "ignored channel" => new XpTarget.Channel(new ChannelId(Guild.General.Id)),
            _ => null
        };
        if (ignored is not null)
            (await Settings.IgnoreXpAsync(GuildId, new ModeratorId(Guild.Owner.Id), new HashSet<XpTarget> { ignored },
                TestContext.Current.CancellationToken)).ShouldBeSaved();
        if (situation == "module off")
            await this._bot.SetModuleAsync(Module.Leveling, false);

        this._bot.SendMessage(author, Guild.General, "hello");

        (await this._bot.AfterSettlingAsync(() => EarnedAsync(author))).ShouldBeEmpty();
    }

    /// <summary>An ignored channel doesn't stop XP in other channels.</summary>
    [Fact]
    public async Task AnIgnoredChannel_DoesNotAffectOtherChannels()
    {
        (await Settings.IgnoreXpAsync(GuildId, new ModeratorId(Guild.Owner.Id),
            new HashSet<XpTarget> { new XpTarget.Channel(new ChannelId(Guild.ModLog.Id)) },
            TestContext.Current.CancellationToken)).ShouldBeSaved();

        this._bot.SendMessage(Guild.User1, Guild.General, "hello");

        (await WaitForEarnedAsync(Guild.User1, 1)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task CrossingALevel_PostsToTheLevelingLog()
    {
        await SetAmountAsync(15);

        this._bot.SendMessage(Guild.User1, Guild.General, "level me");

        var embed = await this._bot.WaitForLevelLogEmbedAsync(e => e["description"]?.GetValue<string>()
                                                                   ==
                                                                   $"{Guild.User1.Mention} has leveled to level 2.");
        embed["footer"]!["text"]!.GetValue<string>().ShouldBe(Guild.User1.Id.ToString());
    }

    [Fact]
    public async Task StayingOnALevel_PostsNothing()
    {
        this._bot.SendMessage(Guild.User1, Guild.General, "hello");
        await WaitForEarnedAsync(Guild.User1, 1);

        (await this._bot.SentAfterSettlingAsync(IsLog("has leveled"))).ShouldBeFalse();
    }

    /// <summary>Reaching a reward's level grants the role, DMs the reward message, and logs it.</summary>
    [Fact]
    public async Task ReachingARewardLevel_GrantsTheRole_DmsTheMessage_AndLogsIt()
    {
        await SetAmountAsync(15);
        await AddRewardAsync(Guild.KickerRoleId, 2, "well done");

        this._bot.SendMessage(Guild.User1, Guild.General, "level me");

        await this._bot.WaitForLevelLogEmbedAsync(e => e["description"]?.GetValue<string>()
                                                       ==
                                                       $"{Guild.User1.Mention} has earned <@&{Guild.KickerRoleId}>");
        Guild.GetMember(Guild.User1).RoleIds.ShouldContain(Guild.KickerRoleId);
        var dm = await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Post
                                                                     && request.Path ==
                                                                     $"channels/{Guild.User1.Id + 1000}/messages");
        dm.Json!["embeds"]![0]!["description"]!.GetValue<string>().ShouldBe("well done");
    }

    /// <summary>
    ///     Only "\n" is turned into a line break. Any other backslash is kept, including Markdown escapes.
    /// </summary>
    [Fact]
    public async Task ARewardMessageWithBackslashes_IsSentAsWritten_ExceptForLineBreaks()
    {
        await SetAmountAsync(15);
        await AddRewardAsync(Guild.KickerRoleId, 2, """well done \o/ \*really\* in C:\dir\nsee you""");

        this._bot.SendMessage(Guild.User1, Guild.General, "level me");

        var dm = await this._bot.Rest.WaitForRequestAsync(request => request.Method == HttpMethod.Post
                                                                     && request.Path ==
                                                                     $"channels/{Guild.User1.Id + 1000}/messages");
        dm.Json!["embeds"]![0]!["description"]!.GetValue<string>()
            .ShouldBe("well done \\o/ \\*really\\* in C:\\dir\nsee you");
    }

    /// <summary>A reward for a higher level isn't granted yet.</summary>
    [Fact]
    public async Task ARewardForAHigherLevel_IsNotGrantedYet()
    {
        await SetAmountAsync(15);
        await AddRewardAsync(Guild.KickerRoleId, 5, null);

        this._bot.SendMessage(Guild.User1, Guild.General, "level me");
        await this._bot.WaitForLevelLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()?.EndsWith("has leveled to level 2.", StringComparison.Ordinal) ==
            true);

        (await this._bot.SentAfterSettlingAsync(IsLog("has earned"))).ShouldBeFalse();
        Guild.GetMember(Guild.User1).RoleIds.ShouldNotContain(Guild.KickerRoleId);
    }

    /// <summary>A reward role above the bot's top role is reported as a setup problem.</summary>
    [Fact]
    public async Task ARewardRoleTheBotCannotGrant_IsReported()
    {
        await SetAmountAsync(15);
        await AddRewardAsync(Guild.HigherRoleId, 2, null);

        this._bot.SendMessage(Guild.User1, Guild.General, "level me");

        await this._bot.WaitForModLogEmbedAsync(e => e["description"]?.GetValue<string>()?.StartsWith(
            $"I could not give these level reward roles:\n- <@&{Guild.HigherRoleId}> is at or above my highest role.",
            StringComparison.Ordinal) == true);
        Guild.GetMember(Guild.User1).RoleIds.ShouldNotContain(Guild.HigherRoleId);
    }

    /// <summary>When the role couldn't be granted, the log doesn't say the member earned it.</summary>
    [Fact]
    public async Task ARewardRoleTheBotCannotGrant_IsNotLoggedAsEarned()
    {
        await SetAmountAsync(15);
        await AddRewardAsync(Guild.HigherRoleId, 2, null);

        this._bot.SendMessage(Guild.User1, Guild.General, "level me");
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()?.StartsWith("I could not give", StringComparison.Ordinal) == true);

        (await this._bot.SentAfterSettlingAsync(IsLog("has earned"))).ShouldBeFalse();
    }

    /// <summary>
    ///     A member with a managed role, such as Server Booster, still gets their reward.
    /// </summary>
    [Fact]
    public async Task AMemberWithAManagedRole_StillEarnsTheReward()
    {
        ulong booster = 0;
        await StartAsync(guild =>
        {
            booster = guild.AddRole("Server Booster", managed: true);
            guild.GrantRole(guild.User1, booster);
        });
        await SetAmountAsync(15);
        await AddRewardAsync(Guild.KickerRoleId, 2, null);

        this._bot.SendMessage(Guild.User1, Guild.General, "level me");

        await this._bot.WaitForLevelLogEmbedAsync(e => e["description"]?.GetValue<string>()
                                                       ==
                                                       $"{Guild.User1.Mention} has earned <@&{Guild.KickerRoleId}>");
        Guild.GetMember(Guild.User1).RoleIds.ShouldBe([booster, Guild.KickerRoleId], true);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A reward role the bot can't grant is reported, and the other rewards are still granted.</summary>
    [Fact]
    public async Task ARewardTheBotCannotGrant_DoesNotBlockTheOthers()
    {
        await SetAmountAsync(15);
        await AddRewardAsync(Guild.HigherRoleId, 2, null);
        await AddRewardAsync(Guild.KickerRoleId, 2, null);

        this._bot.SendMessage(Guild.User1, Guild.General, "level me");

        await this._bot.WaitForLevelLogEmbedAsync(e => e["description"]?.GetValue<string>()
                                                       ==
                                                       $"{Guild.User1.Mention} has earned <@&{Guild.KickerRoleId}>");
        await this._bot.WaitForModLogEmbedAsync(e => e["description"]?.GetValue<string>()?.Contains(
            $"I could not give these level reward roles:\n- <@&{Guild.HigherRoleId}> is at or above my highest role.",
            StringComparison.Ordinal) == true);
        Guild.GetMember(Guild.User1).RoleIds.ShouldBe([Guild.KickerRoleId]);
    }

    /// <summary>After a restart the in-memory cooldown is empty; the stored entry still holds the member back.</summary>
    [Fact]
    public async Task AfterARestart_TheStoredCooldownStillHolds()
    {
        this._bot.SendMessage(Guild.User1, Guild.General, "before");
        await WaitForEarnedAsync(Guild.User1, 1);

        await StartAsync();
        this._bot.SendMessage(Guild.User1, Guild.General, "after");

        (await this._bot.AfterSettlingAsync(() => EarnedAsync(Guild.User1))).Count.ShouldBe(1);
    }

    /// <summary>With the level-up log off and the reward log on, the reward is posted and the level-up isn't.</summary>
    [Fact]
    public async Task WithTheLevelUpLogOff_RewardsAreStillPosted()
    {
        (await Settings.SetLogChannelSetting(GuildLogType.Leveling, GuildId, Owner, null, TestContext.Current.CancellationToken)).ShouldBeSetOrUnchanged();
        await SetAmountAsync(15);
        await AddRewardAsync(Guild.KickerRoleId, 2, null);

        this._bot.SendMessage(Guild.User1, Guild.General, "level me");

        await this._bot.WaitForLevelLogEmbedAsync(e => e["description"]?.GetValue<string>()
                                                       == $"{Guild.User1.Mention} has earned <@&{Guild.KickerRoleId}>");
        (await this._bot.SentAfterSettlingAsync(IsLog("has leveled"))).ShouldBeFalse();
    }

    /// <summary>Each leveling log posts to its own channel.</summary>
    [Fact]
    public async Task TheTwoLogs_PostToTheirOwnChannels()
    {
        (await Settings.SetLogChannelSetting(GuildLogType.LevelRewards, GuildId, Owner, new ChannelId(Guild.General.Id), TestContext.Current.CancellationToken)).ShouldBeSetOrUnchanged();
        await SetAmountAsync(15);
        await AddRewardAsync(Guild.KickerRoleId, 2, null);

        this._bot.SendMessage(Guild.User1, Guild.General, "level me");

        await this._bot.WaitForLevelLogEmbedAsync(e => e["description"]?.GetValue<string>()
                                                       == $"{Guild.User1.Mention} has leveled to level 2.");
        var earned = await this._bot.Rest.WaitForRequestAsync(request =>
            request.Method == HttpMethod.Post && request.Path == $"channels/{Guild.General.Id}/messages"
                                              && request.Body?.Contains("has earned", StringComparison.Ordinal) == true);
        earned.ShouldNotBeNull();
        (await this._bot.SentAfterSettlingAsync(IsLog("has earned"))).ShouldBeFalse();
    }

    private async Task SetAmountAsync(int amount)
        => (await Settings.SetLevelingSettings(GuildId, Owner, LevelSettings.Amount, amount)).ShouldBeSaved();

    private async Task AddRewardAsync(ulong roleId, int level, string? message)
        => (await Settings.SetRewardAsync(GuildId, Owner,
            new RewardEntry(new RoleId(roleId), Level.FromDatabase(level),
                message is null ? null : RewardMessage.Create(message).ShouldSucceed()))).ShouldSucceed();

    private Task<List<EarnedXp>> WaitForEarnedAsync(FakeUser user, int count)
        => GrimoireTestBot.EventuallyAsync(() => EarnedAsync(user), earned => earned.Count >= count);

    private async Task<List<EarnedXp>> EarnedAsync(FakeUser user)
    {
        await using var dbContext = database.CreateDbContext();
        return await dbContext.XpHistory.OfType<EarnedXp>()
            .Where(xp => xp.UserId == new UserId(user.Id) && xp.GuildId == GuildId)
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    private Func<RecordedRequest, bool> IsLog(string text)
        => request => this._bot.IsLevelLogPost(request)
                      && request.Json?["embeds"]?[0]?["description"]?.ToString()
                          .Contains(text, StringComparison.Ordinal) == true;
}
