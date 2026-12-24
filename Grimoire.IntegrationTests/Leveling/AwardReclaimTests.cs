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
using XpOption = Grimoire.Features.Leveling.Awards.XpOption;

namespace Grimoire.IntegrationTests.Leveling;

/// <summary>
///     <c>/Award</c> and <c>/Reclaim</c> cases that <see cref="IgnoreAndAwardTests" /> doesn't cover. The leveling log
///     points at <c>#modlog</c>, so level-ups and rewards show there.
/// </summary>
[Collection(TestCollections.Leveling)]
public sealed class AwardReclaimTests(GrimoireCoreFactory database) : IAsyncLifetime
{
    private GrimoireTestBot _bot = null!;

    private FakeGuild Guild => this._bot.Guild;
    private GuildId GuildId => new(this.Guild.Id);
    private ModeratorId Owner => new(this.Guild.Owner.Id);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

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

    /// <summary>
    ///     An award that reaches a level posts the level-up and grants the reward at once. From 10 XP, 100 more
    ///     is level 5, past the level-3 reward.
    /// </summary>
    [Fact]
    public async Task Award_ThatReachesALevel_PostsTheLevelUp_AndGrantsTheReward_AtOnce()
    {
        await this.AwardFromTenToLevelFiveAsync();

        await this._bot.WaitForLevelLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{this.Guild.User1.Mention} has leveled to level 5."
        );
        await this._bot.WaitForLevelLogEmbedAsync(e =>
            e["description"]?.GetValue<string>()
            == $"{this.Guild.User1.Mention} has earned <@&{this.Guild.KickerRoleId}>"
        );
        this.Guild.GetMember(this.Guild.User1).RoleIds.ShouldContain(this.Guild.KickerRoleId);
    }

    private async Task AwardFromTenToLevelFiveAsync()
    {
        await this._bot.AddRewardAsync(this.Guild.KickerRoleId, 3);
        await this.SeedXpAsync(this.Guild.User1, 10);

        (await this.AwardAsync(this.Guild.User1, 100)).Description.ShouldBe(
            $"{this.Guild.User1.Mention} has been awarded 100 xp.\nNow level 5."
        );
        Field(await this.LevelEmbedAsync(), "Level").ShouldBe("5");
    }

    /// <summary>There is no maximum: two maximum awards still add up and still show in <c>/Level</c>.</summary>
    [Fact]
    public async Task Award_TheMaximumTwice_AddsUp_AndLevelStillAnswers()
    {
        (await this.AwardAsync(this.Guild.User1, int.MaxValue)).Description.ShouldStartWith(
            $"{this.Guild.User1.Mention} has been awarded {int.MaxValue} xp."
        );
        (await this.AwardAsync(this.Guild.User1, int.MaxValue)).Description.ShouldStartWith(
            $"{this.Guild.User1.Mention} has been awarded {int.MaxValue} xp."
        );

        (await this.XpOfAsync(this.Guild.User1)).ShouldBe(4_294_967_294L);
        var embed = (
            await this._bot.RunSlashCommandAndWaitAsync("level", this.Guild.User1)
        ).Embed.ShouldNotBeNull();
        Field(embed, "XP").ShouldBe("4294967294");
        this._bot.Logs.Errors.ShouldBeEmpty();
    }

    /// <summary>There is no rank check: a moderator can award themselves and members above them.</summary>
    [Fact]
    public async Task Award_HasNoRankCheck()
    {
        foreach (var member in new[] { this.Guild.Moderator, this.Guild.Admin, this.Guild.Higher })
            (await this.AwardAsync(member, 7)).Description.ShouldStartWith(
                $"{member.Mention} has been awarded 7 xp."
            );

        (await database.Rows.EntriesAsync(this.GuildId, type: XpSql.Types.Awarded))
            .Map(xp => unchecked((ulong)xp.UserId))
            .ShouldBe([this.Guild.Moderator.Id, this.Guild.Admin.Id, this.Guild.Higher.Id], true);
    }

    /// <summary><c>/Award</c> needs a member: a user who left gets an argument error and nothing is saved.</summary>
    [Fact]
    public async Task Award_ToAUserWhoLeft_IsRefused_AndNothingIsSaved()
    {
        this._bot.MemberLeaves(this.Guild.User1);
        await this._bot.SettleAsync();

        var reply = await this.AwardAsync(this.Guild.User1, 50);

        reply.Description.ShouldBe("Failed to parse user.");
        await this._bot.SettleAsync();
        (await this.XpOfAsync(this.Guild.User1)).ShouldBe(0);
    }

    /// <summary>Ignoring a member only stops earning; they can still be awarded XP.</summary>
    [Fact]
    public async Task Award_ToAnIgnoredMember_IsAccepted()
    {
        await this._bot.IgnoreXpAsync(new XpTarget.Member(new UserId(this.Guild.User1.Id)));

        (await this.AwardAsync(this.Guild.User1, 30)).Description.ShouldStartWith(
            $"{this.Guild.User1.Mention} has been awarded 30 xp."
        );
        (await this.XpOfAsync(this.Guild.User1)).ShouldBe(30);
    }

    /// <summary>Taking all XP leaves the member's reward roles, and <c>/Level</c> drops to level 1.</summary>
    [Fact]
    public async Task ReclaimAll_KeepsTheRewardRoles_AndTheLevelDropsToOne()
    {
        var level2 = this._bot.Rest.CreateRole("L2");
        var level3 = this._bot.Rest.CreateRole("L3");
        this.Guild.GrantRole(this.Guild.User1, level2);
        this.Guild.GrantRole(this.Guild.User1, level3);
        await this.SeedXpAsync(this.Guild.User1, 30);
        Field(await this.LevelEmbedAsync(), "Level").ShouldBe("3");

        (await this.ReclaimAsync(this.Guild.User1, XpOption.All)).Description.ShouldBe(
            $"30 xp has been taken from {this.Guild.User1.Mention}."
        );

        Field(await this.LevelEmbedAsync(), "Level").ShouldBe("1");
        this.Guild.GetMember(this.Guild.User1).RoleIds.ShouldBe([level2, level3], true);
        (
            await this._bot.SentAfterSettlingAsync(request =>
                request.Method == HttpMethod.Delete
                && request.Path.Contains("/roles/", StringComparison.Ordinal)
            )
        ).ShouldBeFalse();
    }

    /// <summary><c>/Reclaim</c> takes any user: XP can be taken from someone who left.</summary>
    [Fact]
    public async Task Reclaim_FromAUserWhoLeft_Works()
    {
        await this.SeedXpAsync(this.Guild.User1, 40);
        this._bot.MemberLeaves(this.Guild.User1);
        await this._bot.SettleAsync();

        (await this.ReclaimAsync(this.Guild.User1, XpOption.All)).Description.ShouldBe(
            $"40 xp has been taken from {this.Guild.User1.Mention}."
        );

        (await database.Rows.EntriesAsync(this.GuildId, type: XpSql.Types.Reclaimed))
            .ShouldHaveSingleItem()
            .Xp.ShouldBe(-40);
        (await this.XpOfAsync(this.Guild.User1)).ShouldBe(0);
    }

    /// <summary>With Leveling off, both commands are refused and nothing is saved.</summary>
    [Theory]
    [InlineData("award")]
    [InlineData("reclaim")]
    public async Task WithLevelingDisabled_IsRefused(string command)
    {
        await this.SeedXpAsync(this.Guild.User1, 40);
        await this._bot.SetModuleAsync(Module.Leveling, false);

        var reply =
            command == "award"
                ? await this.AwardAsync(this.Guild.User1, 10)
                : await this.ReclaimAsync(this.Guild.User1, XpOption.All);

        reply.Description.ShouldBe("This module is disabled in this server.");
        (await this.XpOfAsync(this.Guild.User1)).ShouldBe(40);
    }

    private Task<FakeReply> AwardAsync(FakeUser user, int xp) =>
        this._bot.RunSlashCommandAndWaitAsync(
            "award",
            this.Guild.Moderator,
            SlashOption.User("user", user),
            SlashOption.Integer("xp", xp)
        );

    private Task<FakeReply> ReclaimAsync(FakeUser user, XpOption option) =>
        this._bot.RunSlashCommandAndWaitAsync(
            "reclaim",
            this.Guild.Moderator,
            SlashOption.User("user", user),
            SlashOption.Enum("option", option)
        );

    private async Task<JsonNode> LevelEmbedAsync() =>
        (
            await this._bot.RunSlashCommandAndWaitAsync(
                "level",
                this.Guild.Moderator,
                SlashOption.User("user", this.Guild.User1)
            )
        ).Embed.ShouldNotBeNull();

    private async Task SeedXpAsync(FakeUser user, int xp) =>
        await database.Rows.EarnAsync(this.GuildId, new UserId(user.Id), xp);

    private async Task<long> XpOfAsync(FakeUser user) =>
        await database.Rows.TotalAsync(this.GuildId, new UserId(user.Id));

    private Func<RecordedRequest, bool> IsLog(string text) =>
        request =>
            this._bot.IsLevelLogPost(request)
            && request
                .Json?["embeds"]?[0]?["description"]?.ToString()
                .Contains(text, StringComparison.Ordinal) == true;

    private static string Field(JsonNode embed, string name) =>
        embed["fields"]!.AsArray().Single(field => field!["name"]!.GetValue<string>() == name)![
            "value"
        ]!.GetValue<string>();
}
