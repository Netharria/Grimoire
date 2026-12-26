// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.IntegrationTests.Leveling;
using Grimoire.IntegrationTests.Logging;
using Grimoire.IntegrationTests.Moderation;
using Grimoire.Settings.Domain.Documents;

namespace Grimoire.IntegrationTests.Shared;

/// <summary>
///     <c>/UserInfo</c>. A second guild is stood in for by XP rows with another guild id.
/// </summary>
[Collection(TestCollections.Shared)]
public sealed class UserInfoCommandTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private static readonly Module[] _sectionModules =
    [
        Module.UserLog,
        Module.Leveling,
        Module.Moderation,
    ];

    /// <summary>The User Log section makes the command throw, so most tests leave that module off.</summary>
    private static readonly Module[] _workingSectionModules = [Module.Leveling, Module.Moderation];

    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(this.Guild.Id);

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        this._bot = await GrimoireTestBot.StartAsync(database);
        foreach (var module in _workingSectionModules)
            await this._bot.SetModuleAsync(module, true);
    }

    public async ValueTask DisposeAsync() => await this._bot.DisposeAsync();

    /// <summary>The fields each section adds, in order, and what is always there.</summary>
    [Fact]
    public async Task WithEverySectionEnabled_ShowsEveryField()
    {
        await this._bot.SetModuleAsync(Module.UserLog, true);

        var embed = await this.UserInfoAsync(this.Guild.User1);

        embed["author"]!["name"]!.GetValue<string>().ShouldBe("User info for user1");
        embed["thumbnail"]!["url"]!.GetValue<string>().ShouldNotBeNullOrEmpty();
        FieldNames(embed)
            .ShouldBe([
                "Joined On",
                "Usernames",
                "Display Names",
                "Level",
                "Can Gain Xp",
                "Earned Rewards",
                "Warns",
                "Mutes",
                "Bans",
            ]);
        this._bot.Rest.Unhandled.ShouldBeEmpty();
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>A member shows their join date, and their roles count.</summary>
    [Fact]
    public async Task ForAMember_ShowsTheirJoinDate() =>
        Field(await this.UserInfoAsync(this.Guild.User1), "Joined On").ShouldStartWith("<t:");

    /// <summary>Newest first, at most three, and empty nicknames left out.</summary>
    [Fact]
    public async Task UsernamesAndNicknames_ShowTheNewestThree()
    {
        await this._bot.SetModuleAsync(Module.UserLog, true);
        var userId = new UserId(this.Guild.User1.Id);
        var start = DateTimeOffset.UtcNow.AddMinutes(1);
        foreach (
            var (name, minutes) in new[]
            {
                ("first", 1),
                ("second", 2),
                ("third", 3),
                ("fourth", 4),
            }
        )
        {
            await database.Rows.RecordUsernameAsync(userId, name, start.AddMinutes(minutes));
            await database.Rows.RecordDisplayNameAsync(
                this.GuildId,
                userId,
                $"nick-{name}",
                start.AddMinutes(minutes)
            );
        }

        await database.Rows.Execute(
            LoggingRows.AddEmptyDisplayName(this.GuildId, userId, start.AddMinutes(5))
        );

        var embed = await this.UserInfoAsync(this.Guild.User1);

        Field(embed, "Usernames").ShouldBe("fourth\nthird\nsecond");
        Field(embed, "Display Names").ShouldBe("nick-fourth\nnick-third\nnick-second");
    }

    /// <summary>A user with no history at all, who has never been in the server.</summary>
    [Fact]
    public async Task ForAUserWithNoHistory_ShowsUnknownsAndZeros()
    {
        var stranger = new FakeUser(1_100_000_000_000_000_099, "stranger");

        var embed = await this.UserInfoAsync(stranger);

        Field(embed, "Joined On").ShouldBe("Not On Server");
        Field(embed, "Level").ShouldBe((await this.LevelForXpAsync(0)).ToString());
        Field(embed, "Earned Rewards").ShouldBe("None");
        new[] { "Warns", "Mutes", "Bans" }
            .Select(name => Field(embed, name))
            .ShouldAllBe(count => count == "0");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>The level comes from this guild's XP only.</summary>
    [Fact]
    public async Task Level_CountsOnlyThisGuildsXp()
    {
        await this.SeedXpAsync(this.GuildId, 120, 80);
        await this.SeedXpAsync(new GuildId(1_100_000_000_000_000_999), 100_000);

        Field(await this.UserInfoAsync(this.Guild.User1), "Level")
            .ShouldBe((await this.LevelForXpAsync(200)).ToString());
    }

    [Fact]
    public async Task CanGainXp_IsNoForAnIgnoredMember_AndYesOtherwise()
    {
        Field(await this.UserInfoAsync(this.Guild.User1), "Can Gain Xp").ShouldBe("Yes");

        XpTarget ignored = new XpTarget.Member(new UserId(this.Guild.User1.Id));
        await this._bot.IgnoreXpAsync(ignored);

        Field(await this.UserInfoAsync(this.Guild.User1), "Can Gain Xp").ShouldBe("No");
    }

    /// <summary>The member's roles never reach the check.</summary>
    [Fact]
    public async Task CanGainXp_IsNoForAMemberWithAnIgnoredRole()
    {
        XpTarget ignored = new XpTarget.Role(new RoleId(this.Guild.ModeratorRoleId));
        await this._bot.IgnoreXpAsync(ignored);

        Field(await this.UserInfoAsync(this.Guild.Moderator), "Can Gain Xp").ShouldBe("No");
    }

    /// <summary>Rewards at or below the member's level are listed, others are not.</summary>
    [Fact]
    public async Task EarnedRewards_ListsOnlyRewardsAtOrBelowTheMembersLevel()
    {
        await this.SeedXpAsync(this.GuildId, 5_000);
        var level = await this.LevelForXpAsync(5_000);
        level.ShouldBeGreaterThan(1, "the seeded XP should reach a level above 1");
        await this.AddRewardAsync(this.Guild.ManagerRoleId, level);
        await this.AddRewardAsync(this.Guild.AdminRoleId, level + 1);

        Field(await this.UserInfoAsync(this.Guild.User1), "Earned Rewards")
            .ShouldBe($"<@&{this.Guild.ManagerRoleId}>");
    }

    /// <summary>
    ///     Counts per sin type, limited to the auto-pardon window. Pardoned sins inside the
    ///     window still count.
    /// </summary>
    [Fact]
    public async Task SinCounts_ArePerType_AndExcludeSinsOlderThanTheAutoPardonWindow()
    {
        await this._bot.UpdateSettingAsync<ModerationConfig>(moderation =>
            moderation with
            {
                AutoPardonAfter = AutoPardonWindow.FromDatabase(TimeSpan.FromDays(30)),
            }
        );
        var now = DateTimeOffset.UtcNow;
        await this.SeedSinsAsync(
            (SinType.Warn, now.AddDays(-1)),
            (SinType.Warn, now.AddDays(-2)),
            (SinType.Mute, now.AddDays(-3)),
            (SinType.Ban, now.AddDays(-4)),
            (SinType.Warn, now.AddDays(-40))
        );

        var embed = await this.UserInfoAsync(this.Guild.User1);

        Field(embed, "Warns").ShouldBe("2");
        Field(embed, "Mutes").ShouldBe("1");
        Field(embed, "Bans").ShouldBe("1");
    }

    /// <summary>A section appears only while its module is on.</summary>
    [Theory]
    [InlineData(Module.Leveling, new[] { "Level", "Can Gain Xp", "Earned Rewards" })]
    [InlineData(Module.Moderation, new[] { "Warns", "Mutes", "Bans" })]
    public async Task EachSection_AppearsOnlyWithItsModule(Module module, string[] fields)
    {
        foreach (var other in _workingSectionModules.Where(other => other != module))
            await this._bot.SetModuleAsync(other, false);

        FieldNames(await this.UserInfoAsync(this.Guild.User1)).ShouldBe(["Joined On", .. fields]);
    }

    /// <summary>The User Log section, which currently makes the command throw.</summary>
    [Fact]
    public async Task UserLogSection_AppearsWithItsModule()
    {
        foreach (var other in _workingSectionModules)
            await this._bot.SetModuleAsync(other, false);
        await this._bot.SetModuleAsync(Module.UserLog, true);

        FieldNames(await this.UserInfoAsync(this.Guild.User1))
            .ShouldBe(["Joined On", "Usernames", "Display Names"]);
    }

    [Fact]
    public async Task WithEverySectionDisabled_ShowsOnlyTheJoinDate()
    {
        foreach (var module in _workingSectionModules)
            await this._bot.SetModuleAsync(module, false);

        FieldNames(await this.UserInfoAsync(this.Guild.User1)).ShouldBe(["Joined On"]);
    }

    [Fact]
    public async Task ForTheBot_Works()
    {
        (await this.UserInfoAsync(this.Guild.Bot))["author"]!["name"]!
            .GetValue<string>()
            .ShouldBe("User info for Grimoire");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>UserInfo needs ManageMessages, the same gate as the other moderator commands.</summary>
    [Fact]
    public async Task WithoutManageMessages_IsDenied() =>
        (
            await this._bot.RunSlashCommandAndWaitAsync(
                "user_info",
                this.Guild.User1,
                SlashOption.User("user", this.Guild.User1)
            )
        ).Description.ShouldBe("You do not have the required permissions to use this command.");

    [Fact]
    public async Task AModerator_CanUseIt() =>
        (
            await this._bot.RunSlashCommandAndWaitAsync(
                "user_info",
                this.Guild.Moderator,
                SlashOption.User("user", this.Guild.User1)
            )
        ).Embed!["author"]!["name"]!
            .GetValue<string>()
            .ShouldBe("User info for user1");

    private async Task<JsonNode> UserInfoAsync(FakeUser target)
    {
        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            "user_info",
            this.Guild.Admin,
            SlashOption.User("user", target)
        );
        return reply.Embed
            ?? throw new InvalidOperationException(
                $"No embed in reply: {reply.Message.ToJsonString()}"
            );
    }

    private static string[] FieldNames(JsonNode embed) =>
        [.. (embed["fields"]?.AsArray() ?? []).Select(field => field!["name"]!.GetValue<string>())];

    private static string Field(JsonNode embed, string name) =>
        embed["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == name)![
            "value"
        ]!.GetValue<string>();

    private async Task<int> LevelForXpAsync(long xp) =>
        (await this._bot.LevelSettingsAsync()).Curve.LevelAt(XpTotal.FromSum(xp)).Value;

    private async Task SeedXpAsync(GuildId guildId, params long[] amounts)
    {
        var at = DateTimeOffset.UtcNow;
        foreach (var (amount, index) in amounts.Select((amount, index) => (amount, index)))
            await database.Rows.EarnAsync(
                guildId,
                new UserId(this.Guild.User1.Id),
                (int)amount,
                at.AddMilliseconds(index)
            );
    }

    private Task AddRewardAsync(ulong roleId, int level) => this._bot.AddRewardAsync(roleId, level);

    private async Task SeedSinsAsync(params (SinType Type, DateTimeOffset At)[] sins)
    {
        var actor = new ModerationActor.Moderator(new ModeratorId(this.Guild.Moderator.Id));
        foreach (var (type, at) in sins)
            await database.Rows.SeedSinAsync(
                type,
                actor,
                new UserId(this.Guild.User1.Id),
                this.GuildId,
                at
            );
    }
}
