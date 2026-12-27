// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Net;
using Grimoire.IntegrationTests.Database.SettingsLayer;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Settings.Domain.Documents;
using LanguageExt;

namespace Grimoire.IntegrationTests.Leveling;

/// <summary>
///     <c>/Rewards</c> Add, Remove and View. Reward changes are posted to the mod log, which is <c>#modlog</c>; the
///     leveling log points there too.
/// </summary>
[Collection(TestCollections.Leveling)]
public sealed class RewardCommandsTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(this.Guild.Id);

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.ConfigureModerationAsync();
        await this._bot.SetModuleAsync(Module.Leveling, true);
        await this._bot.SetLogChannelAsync(GuildLogType.Leveling, this.Guild.LevelLog);
        await this._bot.SetLogChannelAsync(GuildLogType.LevelRewards, this.Guild.LevelLog);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    [Fact]
    public async Task Add_StoresTheReward_AndLogsIt()
    {
        var expected = $"<@&{this.Guild.KickerRoleId}> is now a reward at level 3.";

        (await this.AddAsync(this.Guild.KickerRoleId, 3, "well done")).Description.ShouldBe(
            expected
        );

        var reward = (await this.RewardsAsync()).ShouldHaveSingleItem();
        (
            reward.RoleId,
            reward.RewardLevel.Value,
            reward.RewardMessage.Map(message => message.Value)
        ).ShouldBe((new RoleId(this.Guild.KickerRoleId), 3, Prelude.Some("well done")));
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{this.Guild.Admin.Mention} added <@&{this.Guild.KickerRoleId}> as a reward at level 3."
        );
        this._bot.Rest.Requests.ShouldNotContain(request => this._bot.IsLevelLogPost(request));
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>Moving a reward says from where, and that members who have it keep it.</summary>
    [Fact]
    public async Task Add_ForARoleThatIsAlreadyAReward_MovesIt_AndSaysSo()
    {
        await this.AddAsync(this.Guild.KickerRoleId, 3, "old");

        (await this.AddAsync(this.Guild.KickerRoleId, 7, null)).Description.ShouldBe(
            $"<@&{this.Guild.KickerRoleId}> moved from level 3 to level 7. Members who already have it keep it."
        );

        var reward = (await this.RewardsAsync()).ShouldHaveSingleItem();
        (reward.RewardLevel.Value, reward.RewardMessage.IsNone).ShouldBe((7, true));
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{this.Guild.Admin.Mention} moved the <@&{this.Guild.KickerRoleId}> reward from level 3 to level 7."
        );
    }

    /// <summary>The same level with a new message is a message change.</summary>
    [Fact]
    public async Task Add_WithANewMessage_AtTheSameLevel_SaysTheMessageChanged()
    {
        await this.AddAsync(this.Guild.KickerRoleId, 3, "old");

        (await this.AddAsync(this.Guild.KickerRoleId, 3, "new")).Description.ShouldBe(
            $"Updated the message for the <@&{this.Guild.KickerRoleId}> reward (level 3)."
        );

        (await this.RewardsAsync())
            .ShouldHaveSingleItem()
            .RewardMessage.ShouldBeSome()
            .Value.ShouldBe("new");
    }

    /// <summary>Adding the reward already set says so in yellow and logs nothing.</summary>
    [Fact]
    public async Task Add_OfTheRewardAlreadySet_SaysSo_AndLogsNothing()
    {
        await this.AddAsync(this.Guild.KickerRoleId, 3, "same");
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()?.Contains("added", StringComparison.Ordinal)
            == true
        );
        var modLogPosts = this._bot.Rest.Requests.Count(this._bot.IsModLogPost);

        (await this.AddAsync(this.Guild.KickerRoleId, 3, "same")).Description.ShouldBe(
            $"<@&{this.Guild.KickerRoleId}> is already a reward at level 3."
        );

        await this._bot.SettleAsync();
        this._bot.Rest.Requests.Count(this._bot.IsModLogPost).ShouldBe(modLogPosts);
    }

    /// <summary>Run by the owner, whom only the bot's rank stops.</summary>
    [Fact]
    public async Task Add_ARoleAboveTheBot_IsRefused()
    {
        (
            await this.AddAsync(this.Guild.HigherRoleId, 3, null, this.Guild.Owner)
        ).Description.ShouldBe(
            "Grimoire will not be able to apply this reward role because the role has the same or a higher rank than it does."
        );

        (await this.RewardsAsync()).ShouldBeEmpty();
    }

    /// <summary>
    ///     A role level with the bot's top role is refused: the bot's top role must be strictly above it. Run by the
    ///     owner, whom only the bot's rank stops.
    /// </summary>
    [Fact]
    public async Task Add_ARoleLevelWithTheBot_IsRefused()
    {
        var level = this._bot.Rest.CreateRole("Level", 0, FakeGuild.RoleAboveTheBot - 1);

        (await this.AddAsync(level, 3, null, this.Guild.Owner)).Description.ShouldBe(
            "Grimoire will not be able to apply this reward role because the role has the same or a higher rank than it does."
        );

        (await this.RewardsAsync()).ShouldBeEmpty();
    }

    /// <summary>A managed role, such as Server Booster, can't be a reward.</summary>
    [Fact]
    public async Task Add_AManagedRole_IsRefused()
    {
        var booster = this._bot.Rest.CreateRole("Server Booster", managed: true);

        (await this.AddAsync(booster, 3, null)).Description.ShouldBe(
            "That role is managed by an integration, such as a bot or Server Booster, so it can't be given out."
        );

        (await this.RewardsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task View_ListsEveryReward()
    {
        await this.AddAsync(this.Guild.KickerRoleId, 3, "hi");
        await this.AddAsync(this.Guild.BannerRoleId, 5, null);

        var reply = await this.RewardsCommandAsync("view");

        reply.Embed!["author"]!["name"]!.GetValue<string>().ShouldBe("Rewards");
        reply
            .Description.ShouldNotBeNull()
            .Split('\n')
            .ShouldBe(
                [
                    $"Level:3 Role:<@&{this.Guild.KickerRoleId}> Reward Message: hi",
                    $"Level:5 Role:<@&{this.Guild.BannerRoleId}>",
                ],
                true
            );
    }

    [Fact]
    public async Task Remove_DeletesTheReward_AndLogsIt()
    {
        await this.AddAsync(this.Guild.KickerRoleId, 3, null);
        var expected = $"{this.Guild.Admin.Mention} removed <@&{this.Guild.KickerRoleId}> reward";

        (
            await this.RewardsCommandAsync(
                "remove",
                SlashOption.Role("role", this.Guild.KickerRoleId)
            )
        ).Description.ShouldBe(expected);

        (await this.RewardsAsync()).ShouldBeEmpty();
        await this._bot.WaitForModLogEmbedAsync(e =>
            e["description"]?.GetValue<string>() == expected
        );
        this._bot.Rest.Requests.ShouldNotContain(request => this._bot.IsLevelLogPost(request));
    }

    /// <summary>
    ///     <c>/Rewards</c> is registered for everyone; each subcommand checks Manage Guild itself.
    /// </summary>
    [Fact]
    public async Task Add_ByAMemberWithoutManageGuild_IsRefused() =>
        (
            await this._bot.RunSlashCommandAndWaitAsync(
                "rewards",
                this.Guild.Moderator,
                SlashOption.Subcommand(
                    "add",
                    SlashOption.Role("role", this.Guild.KickerRoleId),
                    SlashOption.Integer("level", 3)
                )
            )
        ).Description.ShouldBe("You do not have the required permissions to use this command.");

    /// <summary>A member with Manage Server but not Manage Roles can't make a role above them a reward.</summary>
    [Fact]
    public async Task Add_ByAMemberWithoutManageRoles_IsRefused()
    {
        this.Guild.SetRoles(this.Guild.User1, this.Guild.ManagerRoleId);

        var reply = await this.AddAsync(this.Guild.AdminRoleId, 1, null, this.Guild.User1);

        reply.Description.ShouldBe(
            $"You need **Manage Roles** to choose a role I give out, such as <@&{this.Guild.AdminRoleId}>."
        );
        reply.IsEphemeral.ShouldBeTrue();
        (await this.RewardsAsync()).ShouldBeEmpty();
    }

    /// <summary>An administrator can't make their own top role, or one above it, a reward.</summary>
    [Fact]
    public async Task Add_ARoleAtTheInvokersTopRole_IsRefused()
    {
        var reply = await this.AddAsync(this.Guild.AdminRoleId, 1, null);

        reply.Description.ShouldBe(
            $"<@&{this.Guild.AdminRoleId}> is at or above your highest role, so you can't choose it."
        );
        (await this.RewardsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Remove_ByAMemberWithoutManageGuild_IsRefused()
    {
        await this.AddAsync(this.Guild.KickerRoleId, 3, null);

        (
            await this._bot.RunSlashCommandAndWaitAsync(
                "rewards",
                this.Guild.User1,
                SlashOption.Subcommand("remove", SlashOption.Role("role", this.Guild.KickerRoleId))
            )
        ).Description.ShouldBe("You do not have the required permissions to use this command.");
        (await this.RewardsAsync()).ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData("add")]
    [InlineData("view")]
    public async Task Rewards_NeedTheModule(string subcommand)
    {
        await this._bot.SetModuleAsync(Module.Leveling, false);

        (
            await this.RewardsCommandAsync(
                subcommand,
                subcommand == "add"
                    ?
                    [
                        SlashOption.Role("role", this.Guild.KickerRoleId),
                        SlashOption.Integer("level", 3),
                    ]
                    : []
            )
        ).Description.ShouldBe("This module is disabled in this server.");
    }

    [Fact]
    public async Task Remove_NeedsTheModule()
    {
        await this.AddAsync(this.Guild.KickerRoleId, 3, null);
        await this._bot.SetModuleAsync(Module.Leveling, false);

        (
            await this.RewardsCommandAsync(
                "remove",
                SlashOption.Role("role", this.Guild.KickerRoleId)
            )
        ).Description.ShouldBe("This module is disabled in this server.");
    }

    /// <summary>
    ///     /Level names the next reward from the server's layout, with no role lookup: a reward role that isn't in the
    ///     server is not the next reward, even while role requests fail.
    /// </summary>
    [Fact]
    public async Task Level_LooksUpNoRole_AndSkipsARewardWhoseRoleIsGone()
    {
        const ulong uncachedRole = 1_100_000_000_000_000_399;
        await this.AddRewardDirectlyAsync(uncachedRole, 2, null);
        this._bot.Rest.On(HttpMethod.Get, @"guilds/\d+/roles(/\d+)?", _ =>
            FakeDiscordRest.Error(HttpStatusCode.ServiceUnavailable, 0, "Service Unavailable")
        );

        var embed = (
            await this._bot.RunSlashCommandAndWaitAsync("level", this.Guild.User1)
        ).Embed.ShouldNotBeNull();

        embed["fields"]!
            .AsArray()
            .Single(field => field!["name"]!.GetValue<string>() == "Next Reward")!["value"]!
            .GetValue<string>()
            .ShouldBe("None");
    }

    /// <summary>A deleted role is listed by its id, with no lookup.</summary>
    [Fact]
    public async Task View_ListsADeletedRoleByItsId()
    {
        const ulong deletedRole = 1_100_000_000_000_000_398;
        await this.AddRewardDirectlyAsync(deletedRole, 2, null);

        (await this.RewardsCommandAsync("view")).Description.ShouldBe(
            $"Level:2 Role:<@&{deletedRole}>"
        );
    }

    /// <summary>An empty list says so, not a blank embed.</summary>
    [Fact]
    public async Task View_WithNoRewards_SaysSo() =>
        (await this.RewardsCommandAsync("view")).Description.ShouldBe(
            "This server does not have any rewards."
        );

    /// <summary>
    ///     Two 3,000-character messages don't fit one embed: the second is a follow-up, and each message is shown whole.
    /// </summary>
    [Fact]
    public async Task View_WithLongRewardMessages_IsPaged_WithEachMessageWhole()
    {
        await this.AddRewardDirectlyAsync(this.Guild.KickerRoleId, 2, new string('a', 3000));
        await this.AddRewardDirectlyAsync(this.Guild.BannerRoleId, 4, new string('b', 3000));

        var interaction = this._bot.RunSlashCommand(
            "rewards",
            this.Guild.Admin,
            SlashOption.Subcommand("view")
        );

        await this._bot.Rest.WaitForRequestAsync(interaction.IsOriginalResponseEdit);
        this._bot.ResponseMessageOf(interaction).ShouldNotBeNull()["embeds"]![0]!["description"]!
            .GetValue<string>()
            .ShouldBe(
                $"Level:2 Role:<@&{this.Guild.KickerRoleId}> Reward Message: {new string('a', 3000)}"
            );
        var second = await this._bot.Rest.WaitForRequestAsync(interaction.IsFollowup);
        second.Json!["embeds"]![0]!["description"]!
            .GetValue<string>()
            .ShouldBe(
                $"Level:4 Role:<@&{this.Guild.BannerRoleId}> Reward Message: {new string('b', 3000)}"
            );
    }

    /// <summary>A text command keeps the whole message, not only its first word.</summary>
    [Fact]
    public async Task Add_AsText_KeepsTheWholeMessage()
    {
        this._bot.SendMessage(
            this.Guild.Admin,
            this.Guild.General,
            $"!rewards add {this.Guild.KickerRoleId} 5 Well done, you made it"
        );

        var reward = await GrimoireTestBot.EventuallyAsync(
            async () => (await this.RewardsAsync()).SingleOrDefault(),
            found => found is not null
        );
        reward!.RewardMessage.ShouldBeSome().Value.ShouldBe("Well done, you made it");
        reward.RewardLevel.Value.ShouldBe(5);
    }

    /// <summary>A role that isn't a reward can't be removed, and nothing is recorded or logged.</summary>
    [Fact]
    public async Task Remove_OfARoleThatIsNotAReward_IsRefused()
    {
        var reply = await this.RewardsCommandAsync(
            "remove",
            SlashOption.Role("role", this.Guild.KickerRoleId)
        );

        reply.IsEphemeral.ShouldBeTrue();
        reply.Description.ShouldBe(
            $"Did not find a saved reward for <@&{this.Guild.KickerRoleId}>."
        );
        (
            await SettingsRows.LatestDocument(database.Rows, this.GuildId, SettingsDocument.Rewards)
        ).IsNone.ShouldBeTrue();
    }

    /// <summary>
    ///     The lowest reward level is 1. The option is registered with that minimum, so Discord's client refuses 0, and
    ///     a request that sends it anyway fails DSharpPlus's own check before the command runs. Nothing is stored
    ///     either way.
    /// </summary>
    [Fact]
    public async Task Add_AtLevelZero_IsRefused()
    {
        var level = this._bot.Rest.RegisteredCommands["rewards"]["options"]!
            .AsArray()
            .Single(option => option!["name"]!.GetValue<string>() == "add")!["options"]!
            .AsArray()
            .Single(option => option!["name"]!.GetValue<string>() == "level")!;
        level["min_value"]!.GetValue<int>().ShouldBe(1);

        (
            await this.RewardsCommandAsync(
                "add",
                SlashOption.Role("role", this.Guild.KickerRoleId),
                SlashOption.Integer("level", 0)
            )
        )
            .Description.ShouldNotBeNull()
            .ShouldNotContain("is now a reward");

        (await this._bot.RewardsAsync()).ShouldBeEmpty();
    }

    /// <summary>A message of only spaces is refused, and nothing is stored.</summary>
    [Fact]
    public async Task Add_WithABlankMessage_IsRefused()
    {
        (
            await this.RewardsCommandAsync(
                "add",
                SlashOption.Role("role", this.Guild.KickerRoleId),
                SlashOption.Integer("level", 2),
                SlashOption.String("message", "   ")
            )
        ).Description.ShouldBe("Reward message must be 1–4096 non-whitespace characters.");

        (await this._bot.RewardsAsync()).ShouldBeEmpty();
    }

    private Task AddRewardDirectlyAsync(ulong roleId, int level, string? message) =>
        this._bot.AddRewardAsync(roleId, level, message);

    private Task<FakeReply> RewardsCommandAsync(string subcommand, params SlashOption[] options) =>
        this.RewardsCommandAsync(this.Guild.Admin, subcommand, options);

    private Task<FakeReply> RewardsCommandAsync(
        FakeUser invoker,
        string subcommand,
        params SlashOption[] options
    ) =>
        this._bot.RunSlashCommandAndWaitAsync(
            "rewards",
            invoker,
            SlashOption.Subcommand(subcommand, options)
        );

    /// <summary>As <see cref="FakeGuild.Admin" />, or <paramref name="invoker" />.</summary>
    private Task<FakeReply> AddAsync(
        ulong roleId,
        int level,
        string? message,
        FakeUser? invoker = null
    ) =>
        this.RewardsCommandAsync(
            invoker ?? this.Guild.Admin,
            "add",
            [
                SlashOption.Role("role", roleId),
                SlashOption.Integer("level", level),
                .. message is null
                    ? Array.Empty<SlashOption>()
                    : [SlashOption.String("message", message)],
            ]
        );

    private async Task<IReadOnlySet<RewardEntry>> RewardsAsync() => await this._bot.RewardsAsync();
}
