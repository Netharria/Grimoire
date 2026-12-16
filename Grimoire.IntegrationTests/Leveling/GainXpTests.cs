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
    }

    /// <summary>A message earns the configured amount, with a timeout that ends one timeout period later.</summary>
    [Fact]
    public async Task AMessage_EarnsXp_WithATimeout()
    {
        this._bot.SendMessage(Guild.User1, Guild.General, "hello");

        var earned = (await WaitForEarnedAsync(Guild.User1, 1)).ShouldHaveSingleItem();
        earned.Xp.Value.ShouldBe(XpGainAmount.Default.Value);
        earned.TimeOut.ShouldBe(DateTimeOffset.UtcNow + XpTimeoutPeriod.Default.Value, TimeSpan.FromSeconds(30));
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
                                                                   $"{Guild.User1.MemberMention} has leveled to level 2.");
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
                                                       $"{Guild.User1.MemberMention} has earned <@&{Guild.KickerRoleId}>");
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
    ///     A reward whose role was deleted while Leveling was off is removed at the next XP gain, recorded as removed by
    ///     the bot, and reported once as a setup problem. That happens even when nobody has reached its level yet, and the
    ///     other rewards are still
    ///     granted.
    /// </summary>
    [Fact]
    public async Task ARewardForADeletedRole_IsRemoved_TheModeratorsAreTold_AndTheOthersAreGranted()
    {
        await SetAmountAsync(15);
        var doomed = this._bot.Rest.CreateRole("doomed");
        await AddRewardAsync(doomed, 50, null);
        await AddRewardAsync(Guild.KickerRoleId, 2, null);
        await DeleteRoleWhileLevelingIsOffAsync(doomed);

        this._bot.SendMessage(Guild.User1, Guild.General, "level me");

        var notice = await this._bot.WaitForModLogEmbedAsync(IsRewardsRemovedIssue);
        notice["author"]!["name"]!.GetValue<string>().ShouldBe("Setup problem");
        notice["description"]!.GetValue<string>().ShouldStartWith(
            $"These level rewards were removed because their roles were deleted:\n**Level 50:** role `{doomed}`\n**Fix (by hand):** ");
        await this._bot.WaitForLevelLogEmbedAsync(e => e["description"]?.GetValue<string>()
                                                       ==
                                                       $"{Guild.User1.MemberMention} has earned <@&{Guild.KickerRoleId}>");

        (await Settings.GetLevelingRewardsAsync(GuildId, TestContext.Current.CancellationToken)).ShouldSucceed()
            .Select(reward => reward.RoleId).ShouldBe([new RoleId(Guild.KickerRoleId)]);
        await using var settingsContext = database.CreateSettingsDbContext();
        (await SettingsRows.LatestDocument(settingsContext, GuildId, SettingsDocument.Rewards,
            TestContext.Current.CancellationToken))!.SetBy.ShouldBe(new ModeratorId(Guild.Bot.Id));
    }

    /// <summary>
    ///     Once removed, the reward for a role deleted while Leveling was off isn't removed or reported again.
    /// </summary>
    [Fact]
    public async Task ARewardForADeletedRole_IsOnlyRemovedOnce()
    {
        await SetAmountAsync(15);
        var doomed = this._bot.Rest.CreateRole("doomed");
        await AddRewardAsync(doomed, 50, null);
        await DeleteRoleWhileLevelingIsOffAsync(doomed);

        this._bot.SendMessage(Guild.User1, Guild.General, "first");
        await this._bot.WaitForModLogEmbedAsync(IsRewardsRemovedIssue);
        this._bot.SendMessage(Guild.Moderator, Guild.General, "second");
        await WaitForEarnedAsync(Guild.Moderator, 1);
        await this._bot.SettleAsync();

        this._bot.Rest.Requests.Where(this._bot.IsModLogPost)
            .Count(request => request.Body?.Contains("level rewards were removed", StringComparison.Ordinal) == true)
            .ShouldBe(1);
        await using var settingsContext = database.CreateSettingsDbContext();
        (await SettingsRows.LatestDocument(settingsContext, GuildId, SettingsDocument.Rewards,
            TestContext.Current.CancellationToken))!.Version.ShouldBe(2);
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
                                                       $"{Guild.User1.MemberMention} has earned <@&{Guild.KickerRoleId}>");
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
                                                       $"{Guild.User1.MemberMention} has earned <@&{Guild.KickerRoleId}>");
        await this._bot.WaitForModLogEmbedAsync(e => e["description"]?.GetValue<string>()?.Contains(
            $"I could not give these level reward roles:\n- <@&{Guild.HigherRoleId}> is at or above my highest role.",
            StringComparison.Ordinal) == true);
        Guild.GetMember(Guild.User1).RoleIds.ShouldBe([Guild.KickerRoleId]);
    }

    /// <summary>
    ///     Setup problems are shown once a day per problem, but each removal is a different problem: a second removal on
    ///     the same day is still shown.
    /// </summary>
    [Fact]
    public async Task ASecondRemovalOnTheSameDay_IsStillShown()
    {
        await SetAmountAsync(15);
        var first = this._bot.Rest.CreateRole("first");
        await AddRewardAsync(first, 50, null);
        await DeleteRoleWhileLevelingIsOffAsync(first);
        this._bot.SendMessage(Guild.User1, Guild.General, "first");
        await this._bot.WaitForModLogEmbedAsync(embed => IsRewardsRemovedIssue(embed)
                                                         && embed["description"]!.GetValue<string>()
                                                             .Contains($"`{first}`", StringComparison.Ordinal));

        var second = this._bot.Rest.CreateRole("second");
        await AddRewardAsync(second, 60, null);
        await DeleteRoleWhileLevelingIsOffAsync(second);
        this._bot.SendMessage(Guild.Moderator, Guild.General, "second");

        await this._bot.WaitForModLogEmbedAsync(embed => IsRewardsRemovedIssue(embed)
                                                         && embed["description"]!.GetValue<string>()
                                                             .Contains($"`{second}`", StringComparison.Ordinal));
    }

    private static bool IsRewardsRemovedIssue(JsonNode embed)
        => embed["description"]?.GetValue<string>()
            .StartsWith("These level rewards were removed", StringComparison.Ordinal) == true;

    private async Task SetAmountAsync(int amount)
        => (await Settings.SetLevelingSettings(GuildId, Owner, LevelSettings.Amount, amount)).ShouldBeSaved();

    private async Task AddRewardAsync(ulong roleId, int level, string? message)
        => (await Settings.SetRewardAsync(GuildId, Owner,
            new RewardEntry(new RoleId(roleId), level,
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

    /// <summary>
    ///     Deletes the role while Leveling is off, so the cleanup on delete leaves its reward, then turns Leveling on.
    /// </summary>
    private async Task DeleteRoleWhileLevelingIsOffAsync(ulong role)
    {
        await this._bot.SetModuleAsync(Module.Leveling, false);
        this._bot.Rest.DeleteRole(role);
        await this._bot.SettleAsync();
        await this._bot.SetModuleAsync(Module.Leveling, true);
    }
}
