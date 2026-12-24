// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using DSharpPlus.Entities;
using Grimoire.Features.Leveling.Leaderboard;
using Grimoire.IntegrationTests.FakeDiscord;
using Grimoire.Settings.Domain.Documents;
using LeaderboardOption = Grimoire.Features.Leveling.Leaderboard.LeaderboardOption;
using XpOption = Grimoire.Features.Leveling.Awards.XpOption;

namespace Grimoire.IntegrationTests.Leveling;

/// <summary>
///     <c>/Level</c>, <c>/Leaderboard</c> and <c>LeaderboardRefreshBackgroundTask</c>. XP is seeded directly. The
///     leaderboard reads a materialized view, which tests refresh after seeding and after the reset. With the default
///     settings level 2 starts at 15 XP and level 3 at 23.
/// </summary>
[Collection(TestCollections.Leveling)]
public sealed class LevelAndLeaderboardTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(this.Guild.Id);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        await this.RefreshLeaderboardAsync();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.SetModuleAsync(Module.Leveling, true);
    }

    public async ValueTask DisposeAsync()
    {
        await this._bot.DisposeAsync();
        await database.ResetDatabase();
        await this.RefreshLeaderboardAsync();
    }

    [Fact]
    public async Task Level_WithNoXp_ShowsLevelOne()
    {
        var embed = (await this._bot.RunSlashCommandAndWaitAsync("level", this.Guild.User1)).Embed!;

        embed["title"]!.GetValue<string>().ShouldStartWith("Level and EXP for ");
        Field(embed, "XP").ShouldBe("0");
        Field(embed, "Level").ShouldBe("1");
        Field(embed, "Progress").ShouldBe("0/15");
        Field(embed, "Next Reward").ShouldBe("None");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    [Fact]
    public async Task Level_ShowsTheMembersXpAndProgress()
    {
        await this.SeedXpAsync((this.Guild.User1, 20));

        var embed = (await this._bot.RunSlashCommandAndWaitAsync("level", this.Guild.User1)).Embed!;

        Field(embed, "XP").ShouldBe("20");
        Field(embed, "Level").ShouldBe("2");
        Field(embed, "Progress").ShouldBe("5/8");
    }

    [Fact]
    public async Task Level_ForAnotherUser_ShowsTheirXp()
    {
        await this.SeedXpAsync((this.Guild.Moderator, 7));

        var embed = (
            await this._bot.RunSlashCommandAndWaitAsync(
                "level",
                this.Guild.User1,
                SlashOption.User("user", this.Guild.Moderator)
            )
        ).Embed!;

        Field(embed, "XP").ShouldBe("7");
    }

    /// <summary>
    ///     The reply is ephemeral for members without Manage Messages outside the user command channel, and public for
    ///     moderators or in that channel.
    /// </summary>
    [Theory]
    [InlineData("member", false, true)]
    [InlineData("moderator", false, false)]
    [InlineData("member", true, false)]
    public async Task Level_IsEphemeral_UnlessAModeratorOrInTheUserCommandChannel(
        string who,
        bool inCommandChannel,
        bool ephemeral
    )
    {
        if (inCommandChannel)
            await this._bot.UpdateSettingAsync<GeneralConfig>(general =>
                general with
                {
                    UserCommandChannel = new ChannelId(this.Guild.General.Id),
                }
            );

        var reply = await this._bot.RunSlashCommandAndWaitAsync(
            this.Guild.General,
            "level",
            who == "moderator" ? this.Guild.Moderator : this.Guild.User1
        );

        reply.IsEphemeral.ShouldBe(ephemeral);
    }

    /// <summary>The next reward shows its role and the level it's given at.</summary>
    [Fact]
    public async Task Level_ShowsTheNextRewardAndItsLevel()
    {
        await this.AddRewardAsync(this.Guild.KickerRoleId, 4);

        var embed = (await this._bot.RunSlashCommandAndWaitAsync("level", this.Guild.User1)).Embed!;

        Field(embed, "Next Reward").ShouldBe($"<@&{this.Guild.KickerRoleId}>\n at level 4");
    }

    /// <summary>With several rewards ahead, the nearest one is shown.</summary>
    [Fact]
    public async Task Level_ShowsTheNearestReward()
    {
        await this.AddRewardAsync(this.Guild.BannerRoleId, 9);
        await this.AddRewardAsync(this.Guild.KickerRoleId, 4);
        await this.AddRewardAsync(this.Guild.ManagerRoleId, 6);

        var embed = (await this._bot.RunSlashCommandAndWaitAsync("level", this.Guild.User1)).Embed!;

        Field(embed, "Next Reward").ShouldStartWith($"<@&{this.Guild.KickerRoleId}>");
    }

    [Theory]
    [InlineData("level")]
    [InlineData("leaderboard")]
    public async Task LevelingCommands_NeedTheModule(string command)
    {
        await this._bot.SetModuleAsync(Module.Leveling, false);

        (
            await this._bot.RunSlashCommandAndWaitAsync(
                command,
                this.Guild.User1,
                command == "leaderboard" ? [SlashOption.Enum("option", LeaderboardOption.Top)] : []
            )
        ).Description.ShouldBe("This module is disabled in this server.");
    }

    [Fact]
    public async Task Leaderboard_Top_RanksMembersByXp()
    {
        await this.SeedXpAsync(
            (this.Guild.User1, 10),
            (this.Guild.Moderator, 30),
            (this.Guild.Admin, 20),
            (this.Guild.User1, 5)
        );

        var reply = await this.LeaderboardAsync(LeaderboardOption.Top);

        reply.Embed!["title"]!.GetValue<string>().ShouldBe("Leaderboard");
        reply.Description.ShouldBe(
            string.Join(
                '\n',
                $"**1** {this.Guild.Moderator.Username} **XP:** 30",
                $"**2** {this.Guild.Admin.Username} **XP:** 20",
                $"**3** {this.Guild.User1.Username} **XP:** 15"
            )
        );
        reply.Embed!["footer"]!["text"]!
            .GetValue<string>()
            .ShouldBe("Total Users 3 · Ranks updated");
        reply.Embed!["timestamp"].ShouldNotBeNull();
    }

    /// <summary>The user view shows five places above the member and nine below.</summary>
    [Fact]
    public async Task Leaderboard_User_ShowsTheMembersNeighbourhood()
    {
        var others = Enumerable
            .Range(1, 20)
            .Select(i => new FakeUser(1_100_000_000_000_007_000 + (ulong)i, $"u{i}"))
            .ToArray();
        await this.SeedXpAsync([
            .. others.Select((user, i) => (user, 1000 - (i * 10))),
            (this.Guild.User1, 905),
        ]);

        var lines = (
            await this.LeaderboardAsync(LeaderboardOption.User, this.Guild.User1)
        ).Description!.Split('\n');

        lines.Length.ShouldBe(15);
        lines[0].ShouldStartWith("**6** ");
        lines[5].ShouldBe($"**11** {this.Guild.User1.Username} **XP:** 905");
        lines[^1].ShouldStartWith("**20** ");
    }

    /// <summary>Near the bottom, the window shifts up: fifteen places still show.</summary>
    [Fact]
    public async Task Leaderboard_User_NearTheBottom_StillShowsFifteen()
    {
        var others = Enumerable
            .Range(1, 20)
            .Select(i => new FakeUser(1_100_000_000_000_007_000 + (ulong)i, $"u{i}"))
            .ToArray();
        await this.SeedXpAsync([
            .. others.Select((user, i) => (user, 1000 - (i * 10))),
            (this.Guild.User1, 1),
        ]);

        var lines = (
            await this.LeaderboardAsync(LeaderboardOption.User, this.Guild.User1)
        ).Description!.Split('\n');

        lines.Length.ShouldBe(15);
        lines[0].ShouldStartWith("**7** ");
        lines[^1].ShouldBe($"**21** {this.Guild.User1.Username} **XP:** 1");
    }

    [Fact]
    public async Task Leaderboard_Me_WithNoXp_SaysNotFound() =>
        (await this.LeaderboardAsync(LeaderboardOption.Me)).Description.ShouldBe(
            "User not found on the leaderboard"
        );

    [Fact]
    public async Task Leaderboard_UserOptionWithoutAUser_IsRejected() =>
        (await this.LeaderboardAsync(LeaderboardOption.User)).Description.ShouldBe(
            "You must specify a user when selecting the 'User' option."
        );

    /// <summary>New XP shows on the leaderboard only after the refresh task runs.</summary>
    [Fact]
    public async Task Leaderboard_PicksUpNewXp_AfterTheRefreshTask()
    {
        await this.SeedXpAsync((this.Guild.User1, 10));
        await this.SeedXpAsync(false, (this.Guild.Moderator, 50));

        (await this.LeaderboardAsync(LeaderboardOption.Top)).Description.ShouldBe(
            $"**1** {this.Guild.User1.Username} **XP:** 10"
        );

        await this._bot.RunEffectTickAsync<LeaderboardRefresh>();

        (await this.LeaderboardAsync(LeaderboardOption.Top))
            .Description!.Split('\n')[0]
            .ShouldBe($"**1** {this.Guild.Moderator.Username} **XP:** 50");
    }

    /// <summary>
    ///     <c>/Level</c> for a user who left still shows their XP, under their username, with their user avatar (the
    ///     default one here) and blurple, as they have no banner color.
    /// </summary>
    [Fact]
    public async Task Level_ForAUserWhoLeft_ShowsTheirXp_WithTheirUserProfile()
    {
        await this.SeedXpAsync((this.Guild.User1, 20));
        this._bot.MemberLeaves(this.Guild.User1);

        var embed = (
            await this._bot.RunSlashCommandAndWaitAsync(
                "level",
                this.Guild.Admin,
                SlashOption.User("user", this.Guild.User1)
            )
        ).Embed!;

        embed["title"]!
            .GetValue<string>()
            .ShouldBe($"Level and EXP for {this.Guild.User1.Username}");
        Field(embed, "XP").ShouldBe("20");
        Field(embed, "Level").ShouldBe("2");
        embed["color"]!.GetValue<int>().ShouldBe(DiscordColor.Blurple.Value);
        embed["thumbnail"]!["url"]!.GetValue<string>().ShouldContain("/embed/avatars/");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>
    ///     When the nearest reward's role was deleted and no XP gain has removed that reward yet, Next Reward shows the
    ///     next reward that still has a role.
    /// </summary>
    [Fact]
    public async Task Level_WhenTheNearestRewardsRoleWasDeleted_ShowsTheNextReward()
    {
        var doomed = this._bot.Rest.CreateRole("doomed");
        await this.AddRewardAsync(doomed, 3);
        await this.AddRewardAsync(this.Guild.KickerRoleId, 5);
        this._bot.Rest.DeleteRole(doomed);
        await this._bot.SettleAsync();

        var embed = (await this._bot.RunSlashCommandAndWaitAsync("level", this.Guild.User1)).Embed!;

        Field(embed, "Next Reward").ShouldBe($"<@&{this.Guild.KickerRoleId}>\n at level 5");
    }

    /// <summary>
    ///     Top ignores the <c>user</c> option and shows the top of the list, not the rows around that user, who
    ///     ranks last of 21 here.
    /// </summary>
    [Fact]
    public async Task Leaderboard_Top_WithAUser_IgnoresTheUser()
    {
        var others = Enumerable
            .Range(1, 20)
            .Select(i => new FakeUser(1_100_000_000_000_007_000 + (ulong)i, $"u{i}"))
            .ToArray();
        await this.SeedXpAsync([
            .. others.Select((user, i) => (user, 1000 - (i * 10))),
            (this.Guild.User1, 1),
        ]);

        var reply = await this.LeaderboardAsync(LeaderboardOption.Top, this.Guild.User1);

        var lines = reply.Description!.Split('\n');
        lines.Length.ShouldBe(15);
        lines[0].ShouldBe($"**1** {others[0].Mention} **XP:** 1000");
        lines.ShouldNotContain(line =>
            line.Contains(this.Guild.User1.Username, StringComparison.Ordinal)
        );
        reply.Embed!["footer"]!["text"]!
            .GetValue<string>()
            .ShouldBe("Total Users 21 · Ranks updated");
    }

    /// <summary>A member whose XP was all reclaimed leaves the leaderboard.</summary>
    [Fact]
    public async Task Leaderboard_LeavesOutAMemberReclaimedToZero()
    {
        await this.SeedXpAsync((this.Guild.User1, 10), (this.Guild.Moderator, 30));
        await this._bot.RunSlashCommandAndWaitAsync(
            "reclaim",
            this.Guild.Moderator,
            SlashOption.User("user", this.Guild.User1),
            SlashOption.Enum("option", XpOption.All)
        );
        await GrimoireTestBot.EventuallyAsync(this.XpOfUser1Async, xp => xp == 0);
        await this.RefreshLeaderboardAsync();

        var reply = await this.LeaderboardAsync(LeaderboardOption.Top);

        reply.Description.ShouldBe($"**1** {this.Guild.Moderator.Username} **XP:** 30");
    }

    private Task<FakeReply> LeaderboardAsync(LeaderboardOption option, FakeUser? user = null) =>
        this._bot.RunSlashCommandAndWaitAsync(
            "leaderboard",
            this.Guild.User1,
            [
                SlashOption.Enum("option", option),
                .. user is null ? Array.Empty<SlashOption>() : [SlashOption.User("user", user)],
            ]
        );

    private Task SeedXpAsync(params (FakeUser User, int Xp)[] entries) =>
        this.SeedXpAsync(true, entries);

    private async Task SeedXpAsync(bool refresh, params (FakeUser User, int Xp)[] entries)
    {
        foreach (var entry in entries)
            await database.Rows.EarnAsync(this.GuildId, new UserId(entry.User.Id), entry.Xp);

        if (refresh)
            await this.RefreshLeaderboardAsync();
    }

    private Task RefreshLeaderboardAsync() => database.Rows.RefreshLeaderboardAsync();

    private async Task AddRewardAsync(ulong roleId, int level) =>
        await this._bot.AddRewardAsync(roleId, level);

    private static string Field(JsonNode embed, string name) =>
        embed["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == name)![
            "value"
        ]!.GetValue<string>();

    private async Task<long> XpOfUser1Async() =>
        await database.Rows.TotalAsync(this.GuildId, new UserId(this.Guild.User1.Id));
}
