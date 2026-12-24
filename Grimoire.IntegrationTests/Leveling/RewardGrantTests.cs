// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Net;
using DSharpPlus;
using Grimoire.IntegrationTests.FakeDiscord;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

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
    private const ulong PermissionsWithoutManageRoles =
        FakeGuild.ViewChannelPermission
        | FakeGuild.SendMessagesPermission
        | FakeGuild.EmbedLinksPermission;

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

    /// <summary>Starts the bot, or restarts it on the same database for a test that needs a different guild.</summary>
    private async Task StartAsync(
        Action<FakeGuild>? configureGuild = null,
        TimeProvider? clock = null
    )
    {
        if (this._bot is not null)
            await this._bot.DisposeAsync();
        this._bot = await GrimoireTestBot.StartAsync(
            database,
            configureGuild,
            configureHost: clock is null
                ? null
                : builder => builder.Services.Replace(ServiceDescriptor.Singleton(clock))
        );
        await this._bot.ConfigureModerationAsync();
        await this._bot.SetModuleAsync(Module.Leveling, true);
        await this._bot.SetLogChannelAsync(GuildLogType.Leveling, this.Guild.LevelLog);
        await this._bot.SetLogChannelAsync(GuildLogType.LevelRewards, this.Guild.LevelLog);
    }

    /// <summary>Two rewards reached by one message are both granted, and logged together in one line.</summary>
    [Fact]
    public async Task TwoRewardsReachedAtOnce_AreBothGranted_AndLoggedInOneLine()
    {
        await this.SetAmountAsync(100);
        await this.AddRewardAsync(this.Guild.KickerRoleId, 2, null);
        await this.AddRewardAsync(this.Guild.BannerRoleId, 3, null);

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "big jump");

        var log = await this._bot.WaitForLevelLogEmbedAsync(e =>
            e["description"]
                ?.GetValue<string>()
                .StartsWith($"{this.Guild.User1.Mention} has earned ", StringComparison.Ordinal)
            == true
        );
        log["description"]!.GetValue<string>().ShouldContain($"<@&{this.Guild.KickerRoleId}>");
        log["description"]!.GetValue<string>().ShouldContain($"<@&{this.Guild.BannerRoleId}>");
        this.Guild.GetMember(this.Guild.User1)
            .RoleIds.ShouldBe([this.Guild.KickerRoleId, this.Guild.BannerRoleId], true);
        await this._bot.SettleAsync();
        this.EarnedLogPosts().Count().ShouldBe(1);
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A reward without a message is granted and logged, and no DM is sent.</summary>
    [Fact]
    public async Task ARewardWithoutAMessage_IsGranted_WithoutADm()
    {
        await this.SetAmountAsync(15);
        await this.AddRewardAsync(this.Guild.KickerRoleId, 2, null);

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "level me");

        await this.WaitForEarnedLogAsync(this.Guild.User1, this.Guild.KickerRoleId);
        this.Guild.GetMember(this.Guild.User1).RoleIds.ShouldContain(this.Guild.KickerRoleId);
        (await this._bot.SentAfterSettlingAsync(IsDmTo(this.Guild.User1))).ShouldBeFalse();
    }

    /// <summary>
    ///     With the member's DMs closed, the reward is still granted and logged. The failed DM is an
    ///     information log, not an error.
    /// </summary>
    [Fact]
    public async Task ARewardForAMemberWithClosedDms_IsStillGranted_AndOnlyLoggedAsInformation()
    {
        this._bot.Rest.On(HttpMethod.Post, $"channels/{this.Guild.User1.Id + 1000}/messages", _ =>
            FakeDiscordRest.Error(
                HttpStatusCode.Forbidden,
                50007,
                "Cannot send messages to this user"
            )
        );
        await this.SetAmountAsync(15);
        await this.AddRewardAsync(this.Guild.KickerRoleId, 2, "well done");

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "level me");

        await this.WaitForEarnedLogAsync(this.Guild.User1, this.Guild.KickerRoleId);
        this.Guild.GetMember(this.Guild.User1).RoleIds.ShouldContain(this.Guild.KickerRoleId);
        await this._bot.Logs.WaitForAsync(
            logEvent =>
                logEvent.MessageTemplate.Text.StartsWith(
                    "Could not send the level reward message",
                    StringComparison.Ordinal
                ),
            TimeSpan.FromSeconds(10)
        );
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A member who already holds the reward role gets no grant and no log line.</summary>
    [Fact]
    public async Task ARewardTheMemberAlreadyHolds_IsNotGrantedOrLoggedAgain()
    {
        await this.StartAsync(guild => guild.GrantRole(guild.User1, guild.KickerRoleId));
        await this.SetAmountAsync(15);
        await this.AddRewardAsync(this.Guild.KickerRoleId, 2, "well done");

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "level me");

        await this._bot.WaitForLevelLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{this.Guild.User1.Mention} has leveled to level 2."
        );
        (
            await this._bot.SentAfterSettlingAsync(this.IsRoleGrant(this.Guild.User1))
        ).ShouldBeFalse();
        this.EarnedLogPosts().ShouldBeEmpty();
        this._bot.Rest.Requests.ShouldNotContain(request => IsDmTo(this.Guild.User1)(request));
    }

    /// <summary>A reward role removed by hand is granted again on the member's next earned message.</summary>
    [Fact]
    public async Task ARewardRoleRemovedByHand_IsGrantedAgain_OnTheNextGain()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        await this.StartAsync(clock: clock);
        await this.SetAmountAsync(15);
        await this.AddRewardAsync(this.Guild.KickerRoleId, 2, null);
        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "level me");
        await this.WaitForEarnedLogAsync(this.Guild.User1, this.Guild.KickerRoleId);

        this._bot.SetRolesByHand(this.Guild.User1);
        await GrimoireTestBot.EventuallyAsync(
            () => Task.FromResult(this.MemberRoleCountInTheBotsCache(this.Guild.User1)),
            count => count == 0
        );
        clock.Advance(TimeSpan.FromMinutes(10));
        await this.SetAmountAsync(1);
        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "again");

        await GrimoireTestBot.EventuallyAsync(
            () => Task.FromResult(this.EarnedLogPosts().Count()),
            count => count == 2
        );
        this.Guild.GetMember(this.Guild.User1).RoleIds.ShouldContain(this.Guild.KickerRoleId);
    }

    /// <summary>Without Manage Roles, the reward isn't granted and the moderators are told.</summary>
    [Fact]
    public async Task ARewardWhileTheBotLacksManageRoles_IsReported()
    {
        await this.StartAsync(guild => guild.BotPermissions = PermissionsWithoutManageRoles);
        await this.SetAmountAsync(15);
        await this.AddRewardAsync(this.Guild.KickerRoleId, 2, null);

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "level me");

        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]
                ?.GetValue<string>()
                ?.StartsWith(
                    $"I could not give these level reward roles:\n- <@&{this.Guild.KickerRoleId}>: I don't have **Manage Roles**.",
                    StringComparison.Ordinal
                ) == true
        );
        this.Guild.GetMember(this.Guild.User1).RoleIds.ShouldNotContain(this.Guild.KickerRoleId);
        this.EarnedLogPosts().ShouldBeEmpty();
    }

    /// <summary>XP from <c>/Award</c> grants a reward it reaches at once, without waiting for an earned message.</summary>
    [Fact]
    public async Task ARewardReachedThroughAward_IsGrantedByTheAward()
    {
        await this.AddRewardAsync(this.Guild.KickerRoleId, 2, null);

        await this._bot.RunSlashCommandAndWaitAsync(
            "award",
            this.Guild.Moderator,
            SlashOption.User("user", this.Guild.User1),
            SlashOption.Integer("xp", 50)
        );

        await this.WaitForEarnedLogAsync(this.Guild.User1, this.Guild.KickerRoleId);
        this.Guild.GetMember(this.Guild.User1).RoleIds.ShouldContain(this.Guild.KickerRoleId);
    }

    /// <summary>
    ///     Discord refuses to grant <c>@everyone</c> (the fake answers 400 code 50028). The other reward reached at the
    ///     same level is still granted and logged, without an error.
    /// </summary>
    [Fact]
    public async Task AnEveryoneReward_DoesNotStopTheOtherRewards()
    {
        await this.SetAmountAsync(15);
        await this.AddRewardAsync(this.Guild.Id, 2, null);
        await this.AddRewardAsync(this.Guild.KickerRoleId, 2, null);

        this._bot.SendMessage(this.Guild.User1, this.Guild.General, "level me");

        await this.WaitForEarnedLogAsync(this.Guild.User1, this.Guild.KickerRoleId);
        this.Guild.GetMember(this.Guild.User1).RoleIds.ShouldContain(this.Guild.KickerRoleId);
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary><c>/Rewards Add</c> refuses <c>@everyone</c>, which can't be granted.</summary>
    [Fact]
    public async Task AddingEveryoneAsAReward_IsRefused()
    {
        var reply = await this.AddRewardCommandAsync(this.Guild.Id);

        reply.IsEphemeral.ShouldBeTrue();
        reply.Description.ShouldBe("@everyone can't be a reward: every member already has it.");
        (await this._bot.RewardsAsync()).ShouldBeEmpty();
    }

    /// <summary>When the bot lacks Manage Roles, <c>/Rewards Add</c> refuses the role, privately.</summary>
    [Fact]
    public async Task AddingARewardWhileTheBotLacksManageRoles_IsRefused()
    {
        await this.StartAsync(guild => guild.BotPermissions = PermissionsWithoutManageRoles);

        var reply = await this.AddRewardCommandAsync(this.Guild.KickerRoleId);

        reply.IsEphemeral.ShouldBeTrue();
        reply.Description.ShouldBe(
            $"I can't give <@&{this.Guild.KickerRoleId}>: I don't have **Manage Roles**."
        );
        (await this._bot.RewardsAsync()).ShouldBeEmpty();
    }

    private Task<FakeReply> AddRewardCommandAsync(ulong roleId) =>
        this._bot.RunSlashCommandAndWaitAsync(
            "rewards",
            this.Guild.Admin,
            SlashOption.Subcommand(
                "add",
                SlashOption.Role("role", roleId),
                SlashOption.Integer("level", 2)
            )
        );

    private int MemberRoleCountInTheBotsCache(FakeUser user) =>
        this
            ._bot.Services.GetRequiredService<DiscordClient>()
            .Guilds[this.Guild.Id]
            .Members.TryGetValue(user.Id, out var member)
            ? member.Roles.Count()
            : -1;

    private static Func<RecordedRequest, bool> IsDmTo(FakeUser user) =>
        request =>
            request.Method == HttpMethod.Post
            && request.Path == $"channels/{user.Id + 1000}/messages";

    private Func<RecordedRequest, bool> IsRoleGrant(FakeUser user) =>
        request =>
            request.Method == HttpMethod.Put
            && request.Path.StartsWith(
                $"guilds/{this.Guild.Id}/members/{user.Id}/roles/",
                StringComparison.Ordinal
            );

    private IEnumerable<RecordedRequest> EarnedLogPosts() =>
        this._bot.Rest.Requests.Where(request =>
            this._bot.IsLevelLogPost(request)
            && request.Body?.Contains("has earned", StringComparison.Ordinal) == true
        );

    private Task WaitForEarnedLogAsync(FakeUser user, ulong roleId) =>
        this._bot.WaitForLevelLogEmbedAsync(e =>
            e["description"]?.GetValue<string>() == $"{user.Mention} has earned <@&{roleId}>"
        );

    private Task SetAmountAsync(int amount) =>
        this._bot.SetLevelSettingAsync(LevelSettings.Amount, amount);

    private Task AddRewardAsync(ulong roleId, int level, string? message) =>
        this._bot.AddRewardAsync(roleId, level, message);
}
