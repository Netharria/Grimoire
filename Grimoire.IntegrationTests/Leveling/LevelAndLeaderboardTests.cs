// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.Json.Nodes;
using Grimoire.Features.Leveling;
using Grimoire.Features.Leveling.Leaderboard;
using Grimoire.IntegrationTests.FakeDiscord;
using Microsoft.Extensions.DependencyInjection;
using LeaderboardOption = Grimoire.Features.Leveling.Leaderboard.LeaderboardOption;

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
    private SettingsModule Settings => this._bot.Services.GetRequiredService<SettingsModule>();
    private GuildId GuildId => new(Guild.Id);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ResetDatabase();
        await RefreshLeaderboardAsync();
        this._bot = await GrimoireTestBot.StartAsync(database);
        await this._bot.SetModuleAsync(Module.Leveling, true);
    }

    public async ValueTask DisposeAsync()
    {
        await this._bot.DisposeAsync();
        await database.ResetDatabase();
        await RefreshLeaderboardAsync();
    }

    [Fact]
    public async Task Level_WithNoXp_ShowsLevelOne()
    {
        var embed = (await this._bot.RunSlashCommandAndWaitAsync("level", Guild.User1)).Embed!;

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
        await SeedXpAsync((Guild.User1, 20));

        var embed = (await this._bot.RunSlashCommandAndWaitAsync("level", Guild.User1)).Embed!;

        Field(embed, "XP").ShouldBe("20");
        Field(embed, "Level").ShouldBe("2");
        Field(embed, "Progress").ShouldBe("5/8");
    }

    [Fact]
    public async Task Level_ForAnotherUser_ShowsTheirXp()
    {
        await SeedXpAsync((Guild.Moderator, 7));

        var embed = (await this._bot.RunSlashCommandAndWaitAsync("level", Guild.User1,
            SlashOption.User("user", Guild.Moderator))).Embed!;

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
    public async Task Level_IsEphemeral_UnlessAModeratorOrInTheUserCommandChannel(string who, bool inCommandChannel,
        bool ephemeral)
    {
        if (inCommandChannel)
            (await Settings.SetUserCommandChannelSetting(GuildId, new ModeratorId(Guild.Owner.Id),
                new ChannelId(Guild.General.Id), TestContext.Current.CancellationToken)).ShouldBeSetOrUnchanged();

        var reply = await this._bot.RunSlashCommandAndWaitAsync(Guild.General, "level",
            who == "moderator" ? Guild.Moderator : Guild.User1);

        reply.IsEphemeral.ShouldBe(ephemeral);
    }

    /// <summary>The next reward shows its role and the level it's given at.</summary>
    [Fact]
    public async Task Level_ShowsTheNextRewardAndItsLevel()
    {
        await AddRewardAsync(Guild.KickerRoleId, 4);

        var embed = (await this._bot.RunSlashCommandAndWaitAsync("level", Guild.User1)).Embed!;

        Field(embed, "Next Reward").ShouldBe($"<@&{Guild.KickerRoleId}>\n at level 4");
    }

    /// <summary>With several rewards ahead, the nearest one is shown.</summary>
    [Fact]
    public async Task Level_ShowsTheNearestReward()
    {
        await AddRewardAsync(Guild.BannerRoleId, 9);
        await AddRewardAsync(Guild.KickerRoleId, 4);
        await AddRewardAsync(Guild.ManagerRoleId, 6);

        var embed = (await this._bot.RunSlashCommandAndWaitAsync("level", Guild.User1)).Embed!;

        Field(embed, "Next Reward").ShouldStartWith($"<@&{Guild.KickerRoleId}>");
    }

    [Theory]
    [InlineData("level")]
    [InlineData("leaderboard")]
    public async Task LevelingCommands_NeedTheModule(string command)
    {
        await this._bot.SetModuleAsync(Module.Leveling, false);

        (await this._bot.RunSlashCommandAndWaitAsync(command, Guild.User1, command == "leaderboard"
                ? [SlashOption.Enum("option", LeaderboardOption.Top)]
                : []))
            .Description.ShouldBe("This module is disabled in this server.");
    }

    [Fact]
    public async Task Leaderboard_Top_RanksMembersByXp()
    {
        await SeedXpAsync((Guild.User1, 10), (Guild.Moderator, 30), (Guild.Admin, 20), (Guild.User1, 5));

        var reply = await LeaderboardAsync(LeaderboardOption.Top);

        reply.Embed!["title"]!.GetValue<string>().ShouldBe("Leaderboard");
        reply.Description.ShouldBe(string.Join('\n',
            $"**1** {Guild.Moderator.Username} **XP:** 30",
            $"**2** {Guild.Admin.Username} **XP:** 20",
            $"**3** {Guild.User1.Username} **XP:** 15"));
        reply.Embed!["footer"]!["text"]!.GetValue<string>().ShouldBe("Total Users 3 · Ranks updated");
        reply.Embed!["timestamp"].ShouldNotBeNull();
    }

    /// <summary>The user view shows five places above the member and nine below.</summary>
    [Fact]
    public async Task Leaderboard_User_ShowsTheMembersNeighbourhood()
    {
        var others = Enumerable.Range(1, 20).Select(i => new FakeUser(1_100_000_000_000_007_000 + (ulong)i, $"u{i}"))
            .ToArray();
        await SeedXpAsync([.. others.Select((user, i) => (user, 1000 - (i * 10))), (Guild.User1, 905)]);

        var lines = (await LeaderboardAsync(LeaderboardOption.User, Guild.User1)).Description!.Split('\n');

        lines.Length.ShouldBe(15);
        lines[0].ShouldStartWith("**6** ");
        lines[5].ShouldBe($"**11** {Guild.User1.Username} **XP:** 905");
        lines[^1].ShouldStartWith("**20** ");
    }

    /// <summary>Near the bottom, the window shifts up: fifteen places still show.</summary>
    [Fact]
    public async Task Leaderboard_User_NearTheBottom_StillShowsFifteen()
    {
        var others = Enumerable.Range(1, 20).Select(i => new FakeUser(1_100_000_000_000_007_000 + (ulong)i, $"u{i}"))
            .ToArray();
        await SeedXpAsync([.. others.Select((user, i) => (user, 1000 - (i * 10))), (Guild.User1, 1)]);

        var lines = (await LeaderboardAsync(LeaderboardOption.User, Guild.User1)).Description!.Split('\n');

        lines.Length.ShouldBe(15);
        lines[0].ShouldStartWith("**7** ");
        lines[^1].ShouldBe($"**21** {Guild.User1.Username} **XP:** 1");
    }

    [Fact]
    public async Task Leaderboard_Me_WithNoXp_SaysNotFound()
        => (await LeaderboardAsync(LeaderboardOption.Me)).Description.ShouldBe("User not found on the leaderboard");

    [Fact]
    public async Task Leaderboard_UserOptionWithoutAUser_IsRejected()
        => (await LeaderboardAsync(LeaderboardOption.User)).Description
            .ShouldBe("You must specify a user when selecting the 'User' option.");

    /// <summary>New XP shows on the leaderboard only after the refresh task runs.</summary>
    [Fact]
    public async Task Leaderboard_PicksUpNewXp_AfterTheRefreshTask()
    {
        await SeedXpAsync((Guild.User1, 10));
        await SeedXpAsync(false, (Guild.Moderator, 50));

        (await LeaderboardAsync(LeaderboardOption.Top)).Description.ShouldBe($"**1** {Guild.User1.Username} **XP:** 10");

        await this._bot.RunEffectTickAsync<LeaderboardRefresh>();

        (await LeaderboardAsync(LeaderboardOption.Top)).Description!.Split('\n')[0]
            .ShouldBe($"**1** {Guild.Moderator.Username} **XP:** 50");
    }

    private Task<FakeReply> LeaderboardAsync(LeaderboardOption option, FakeUser? user = null)
        => this._bot.RunSlashCommandAndWaitAsync("leaderboard", Guild.User1,
        [
            SlashOption.Enum("option", option),
            .. user is null ? Array.Empty<SlashOption>() : [SlashOption.User("user", user)]
        ]);

    private Task SeedXpAsync(params (FakeUser User, int Xp)[] entries) => SeedXpAsync(true, entries);

    private async Task SeedXpAsync(bool refresh, params (FakeUser User, int Xp)[] entries)
    {
        await using (var seed = database.CreateDbContext())
        {
            seed.XpHistory.AddRange(entries.Select(entry => EarnedXp.Create(
                PositiveXpAmount.Create(entry.Xp).ShouldSucceed(),
                new UserId(entry.User.Id), GuildId, DateTimeOffset.UtcNow.AddMinutes(-10))));
            await seed.SaveChangesAsync(Token);
        }

        if (refresh)
            await RefreshLeaderboardAsync();
    }

    private async Task RefreshLeaderboardAsync()
    {
        await using var dbContext = database.CreateDbContext();
        await dbContext.Database.ExecuteSqlRawAsync("REFRESH MATERIALIZED VIEW leaderboard_view", Token);
    }

    private async Task AddRewardAsync(ulong roleId, int level)
        => (await Settings.SetRewardAsync(GuildId, new ModeratorId(Guild.Owner.Id),
            new RewardEntry(new RoleId(roleId), Level.FromDatabase(level), null))).ShouldSucceed();

    private static string Field(JsonNode embed, string name)
        => embed["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == name)!["value"]!
            .GetValue<string>();
}
