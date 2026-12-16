// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Net;
using DSharpPlus;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Settings.Domain.Values;
using Microsoft.Extensions.DependencyInjection;

namespace Grimoire.IntegrationTests.Leveling;

/// <summary>
///     Reward roles on XP gain, beyond <see cref="GainXpTests" />: several rewards at once, rewards without a message
///     or with DMs closed, rewards already held or removed by hand, a bot without Manage Roles, rewards reached through
///     <c>/Award</c>, and <c>@everyone</c> as a reward, plus the matching <c>/Rewards Add</c> checks. The leveling log
///     points at <c>#modlog</c>. With an amount of 15, one message reaches level 2; with 100, level 5.
/// </summary>
[Collection(TestCollections.Leveling)]
public sealed class RewardGrantTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    /// <summary>Enough for the mod log and DMs, without Manage Roles.</summary>
    private const ulong PermissionsWithoutManageRoles = FakeGuild.ViewChannelPermission |
                                                        FakeGuild.SendMessagesPermission
                                                        | FakeGuild.EmbedLinksPermission;

    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private SettingsModule Settings => this._bot.Services.GetRequiredService<SettingsModule>();
    private GuildId GuildId => new(Guild.Id);
    private ModeratorId Owner => new(Guild.Owner.Id);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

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

    /// <summary>Two rewards reached by one message are both granted, and logged together in one line.</summary>
    [Fact]
    public async Task TwoRewardsReachedAtOnce_AreBothGranted_AndLoggedInOneLine()
    {
        await SetAmountAsync(100);
        await AddRewardAsync(Guild.KickerRoleId, 2, null);
        await AddRewardAsync(Guild.BannerRoleId, 3, null);

        this._bot.SendMessage(Guild.User1, Guild.General, "big jump");

        var log = await this._bot.WaitForLevelLogEmbedAsync(e => e["description"]?.GetValue<string>()
            .StartsWith($"{Guild.User1.MemberMention} has earned ", StringComparison.Ordinal) == true);
        log["description"]!.GetValue<string>().ShouldContain($"<@&{Guild.KickerRoleId}>");
        log["description"]!.GetValue<string>().ShouldContain($"<@&{Guild.BannerRoleId}>");
        Guild.GetMember(Guild.User1).RoleIds.ShouldBe([Guild.KickerRoleId, Guild.BannerRoleId], true);
        await this._bot.SettleAsync();
        EarnedLogPosts().Count().ShouldBe(1);
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A reward without a message is granted and logged, and no DM is sent.</summary>
    [Fact]
    public async Task ARewardWithoutAMessage_IsGranted_WithoutADm()
    {
        await SetAmountAsync(15);
        await AddRewardAsync(Guild.KickerRoleId, 2, null);

        this._bot.SendMessage(Guild.User1, Guild.General, "level me");

        await WaitForEarnedLogAsync(Guild.User1, Guild.KickerRoleId);
        Guild.GetMember(Guild.User1).RoleIds.ShouldContain(Guild.KickerRoleId);
        (await this._bot.SentAfterSettlingAsync(IsDmTo(Guild.User1))).ShouldBeFalse();
    }

    /// <summary>
    ///     With the member's DMs closed, the reward is still granted and logged. The failed DM is an
    ///     information log, not an error.
    /// </summary>
    [Fact]
    public async Task ARewardForAMemberWithClosedDms_IsStillGranted_AndOnlyLoggedAsInformation()
    {
        this._bot.Rest.On(HttpMethod.Post, $"channels/{Guild.User1.Id + 1000}/messages",
            _ => FakeDiscordRest.Error(HttpStatusCode.Forbidden, 50007, "Cannot send messages to this user"));
        await SetAmountAsync(15);
        await AddRewardAsync(Guild.KickerRoleId, 2, "well done");

        this._bot.SendMessage(Guild.User1, Guild.General, "level me");

        await WaitForEarnedLogAsync(Guild.User1, Guild.KickerRoleId);
        Guild.GetMember(Guild.User1).RoleIds.ShouldContain(Guild.KickerRoleId);
        await this._bot.Logs.WaitForAsync(logEvent => logEvent.MessageTemplate.Text.StartsWith(
            "Failure to send reward message", StringComparison.Ordinal), TimeSpan.FromSeconds(10));
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A member who already holds the reward role gets no grant and no log line.</summary>
    [Fact]
    public async Task ARewardTheMemberAlreadyHolds_IsNotGrantedOrLoggedAgain()
    {
        await StartAsync(guild => guild.GrantRole(guild.User1, guild.KickerRoleId));
        await SetAmountAsync(15);
        await AddRewardAsync(Guild.KickerRoleId, 2, "well done");

        this._bot.SendMessage(Guild.User1, Guild.General, "level me");

        await this._bot.WaitForLevelLogEmbedAsync(e => e["description"]?.GetValue<string>()
                                                       == $"{Guild.User1.MemberMention} has leveled to level 2.");
        (await this._bot.SentAfterSettlingAsync(IsRoleGrant(Guild.User1))).ShouldBeFalse();
        EarnedLogPosts().ShouldBeEmpty();
        this._bot.Rest.Requests.ShouldNotContain(request => IsDmTo(Guild.User1)(request));
    }

    /// <summary>A reward role removed by hand is granted again on the member's next earned message.</summary>
    [Fact]
    public async Task ARewardRoleRemovedByHand_IsGrantedAgain_OnTheNextGain()
    {
        await SetAmountAsync(15);
        await AddRewardAsync(Guild.KickerRoleId, 2, null);
        this._bot.SendMessage(Guild.User1, Guild.General, "level me");
        await WaitForEarnedLogAsync(Guild.User1, Guild.KickerRoleId);

        this._bot.SetRolesByHand(Guild.User1);
        await GrimoireTestBot.EventuallyAsync(() => Task.FromResult(MemberRoleCountInTheBotsCache(Guild.User1)),
            count => count == 0);
        await BackdateTimeoutsAsync(Guild.User1, TimeSpan.FromMinutes(10));
        await SetAmountAsync(1);
        this._bot.SendMessage(Guild.User1, Guild.General, "again");

        await GrimoireTestBot.EventuallyAsync(() => Task.FromResult(EarnedLogPosts().Count()), count => count == 2);
        Guild.GetMember(Guild.User1).RoleIds.ShouldContain(Guild.KickerRoleId);
    }

    /// <summary>Without Manage Roles, the reward isn't granted and the moderators are told.</summary>
    [Fact]
    public async Task ARewardWhileTheBotLacksManageRoles_IsReported()
    {
        await StartAsync(guild => guild.BotPermissions = PermissionsWithoutManageRoles);
        await SetAmountAsync(15);
        await AddRewardAsync(Guild.KickerRoleId, 2, null);

        this._bot.SendMessage(Guild.User1, Guild.General, "level me");

        await this._bot.WaitForModLogEmbedAsync(e => e["description"]?.GetValue<string>()?.StartsWith(
            $"I could not give these level reward roles:\n- <@&{Guild.KickerRoleId}>: I don't have **Manage Roles**.",
            StringComparison.Ordinal) == true);
        Guild.GetMember(Guild.User1).RoleIds.ShouldNotContain(Guild.KickerRoleId);
        EarnedLogPosts().ShouldBeEmpty();
    }

    /// <summary>
    ///     XP from <c>/Award</c> doesn't grant a reward by itself; the role comes with the member's next earned
    ///     message.
    /// </summary>
    [Fact]
    public async Task ARewardReachedThroughAward_IsGrantedOnTheNextEarnedMessage()
    {
        await AddRewardAsync(Guild.KickerRoleId, 2, null);

        await this._bot.RunSlashCommandAndWaitAsync("award", Guild.Moderator,
            SlashOption.User("user", Guild.User1), SlashOption.Integer("xp", 50));

        (await this._bot.SentAfterSettlingAsync(IsRoleGrant(Guild.User1))).ShouldBeFalse();
        Guild.GetMember(Guild.User1).RoleIds.ShouldNotContain(Guild.KickerRoleId);

        this._bot.SendMessage(Guild.User1, Guild.General, "hello");

        await WaitForEarnedLogAsync(Guild.User1, Guild.KickerRoleId);
        Guild.GetMember(Guild.User1).RoleIds.ShouldContain(Guild.KickerRoleId);
    }

    /// <summary>
    ///     Discord refuses to grant <c>@everyone</c> (the fake answers 400 code 50028). The other reward reached at the
    ///     same level is still granted and logged, without an error.
    /// </summary>
    [Fact(Skip =
        "Fails: the grant loop only catches UnauthorizedException, so the refused @everyone grant throws out of the handler and the 'has earned' log is skipped. KI-75")]
    public async Task AnEveryoneReward_DoesNotStopTheOtherRewards()
    {
        await SetAmountAsync(15);
        await AddRewardAsync(Guild.Id, 2, null);
        await AddRewardAsync(Guild.KickerRoleId, 2, null);

        this._bot.SendMessage(Guild.User1, Guild.General, "level me");

        await WaitForEarnedLogAsync(Guild.User1, Guild.KickerRoleId);
        Guild.GetMember(Guild.User1).RoleIds.ShouldContain(Guild.KickerRoleId);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary><c>/Rewards Add</c> refuses <c>@everyone</c>, which can't be granted.</summary>
    [Fact(Skip = "Fails: /Rewards Add checks only managed roles and rank, so @everyone is stored as a reward. KI-75")]
    public async Task AddingEveryoneAsAReward_IsRefused()
    {
        var reply = await AddRewardCommandAsync(Guild.Id);

        reply.Description.ShouldNotBeNull().ShouldStartWith("Was not able to update the rewards for the server:");
        (await Settings.GetLevelingRewardsAsync(GuildId, TestContext.Current.CancellationToken)).ShouldSucceed()
            .ShouldBeEmpty();
    }

    /// <summary>When the bot lacks Manage Roles, <c>/Rewards Add</c> warns that it can't grant the role.</summary>
    [Fact(Skip =
        "Fails: /Rewards Add doesn't check Manage Roles; the reward is accepted and fails only when reached. KI-76")]
    public async Task AddingARewardWhileTheBotLacksManageRoles_Warns()
    {
        await StartAsync(guild => guild.BotPermissions = PermissionsWithoutManageRoles);

        var reply = await AddRewardCommandAsync(Guild.KickerRoleId);

        reply.Description.ShouldNotBeNull().ShouldContain("Manage Roles");
    }

    private Task<FakeReply> AddRewardCommandAsync(ulong roleId)
        => this._bot.RunSlashCommandAndWaitAsync("rewards", Guild.Admin, SlashOption.Subcommand("add",
            SlashOption.Role("role", roleId), SlashOption.Integer("level", 2)));

    private int MemberRoleCountInTheBotsCache(FakeUser user)
        => this._bot.Services.GetRequiredService<DiscordClient>().Guilds[Guild.Id].Members
            .TryGetValue(user.Id, out var member)
            ? member.Roles.Count()
            : -1;

    private Func<RecordedRequest, bool> IsDmTo(FakeUser user)
        => request => request.Method == HttpMethod.Post && request.Path == $"channels/{user.Id + 1000}/messages";

    private Func<RecordedRequest, bool> IsRoleGrant(FakeUser user)
        => request => request.Method == HttpMethod.Put
                      && request.Path.StartsWith($"guilds/{Guild.Id}/members/{user.Id}/roles/",
                          StringComparison.Ordinal);

    private IEnumerable<RecordedRequest> EarnedLogPosts()
        => this._bot.Rest.Requests.Where(request => this._bot.IsLevelLogPost(request)
                                                    && request.Body?.Contains("has earned", StringComparison.Ordinal) ==
                                                    true);

    private Task WaitForEarnedLogAsync(FakeUser user, ulong roleId)
        => this._bot.WaitForLevelLogEmbedAsync(e => e["description"]?.GetValue<string>()
                                                    == $"{user.MemberMention} has earned <@&{roleId}>");

    private async Task SetAmountAsync(int amount)
        => (await Settings.SetLevelingSettings(GuildId, Owner, LevelSettings.Amount, amount)).ShouldBeSaved();

    private async Task AddRewardAsync(ulong roleId, int level, string? message)
        => (await Settings.SetRewardAsync(GuildId, Owner,
            new RewardEntry(new RoleId(roleId), level,
                message is null ? null : RewardMessage.Create(message).ShouldSucceed()))).ShouldSucceed();

    /// <summary>Moves the member's timeouts back, as if <paramref name="by" /> had passed. The timeout is part of the key.</summary>
    private async Task BackdateTimeoutsAsync(FakeUser user, TimeSpan by)
    {
        await using var dbContext = database.CreateDbContext();
        await dbContext.Database.ExecuteSqlAsync(
            $"""UPDATE "XpHistory" SET "TimeOut" = "TimeOut" - {by} WHERE "UserId" = {(decimal)user.Id} AND "GuildId" = {(decimal)Guild.Id}""",
            Token);
    }
}
