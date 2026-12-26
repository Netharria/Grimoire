// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Leveling;
using Grimoire.Features.Leveling.Awards;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Features.Leveling.LevelingFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Leveling.Awards;

/// <summary><c>/Award</c> against the fake runtime: the write, then the level-up and the rewards it reached.</summary>
public sealed class AwardXpTests
{
    private readonly TestEnv _env = Seeded(new TestEnv());

    private Seq<string> Adjusted =>
        this
            ._env.Telemetry.Counts.Filter(count => count.Counter == Counter.XpAdjusted)
            .Map(count =>
                $"{count.Tags.Find(LevelingTelemetry.XpAdjustment)} {count.Tags.Find(LevelingTelemetry.XpLevelUp)}"
            );

    private static AwardRequest Request(long xp) =>
        AwardRequest
            .Validate(Slash("Award"), new AwardInput(Call(), TheEarner, xp))
            .ShouldSucceed();

    private Task<Fin<Reply>> Run(long xp) =>
        this._env.Run(AwardXp<GrimoireRuntime>.Run(Request(xp)));

    private void TotalBefore(long before, bool recorded = true) =>
        this._env.Database.Returns(XpSql.AwardName, new XpSql.Awarding(before, recorded));

    private Seq<string> Posts(GuildLogType type) =>
        this
            ._env.GuildLog.Sent.Filter(post => post.Type == type)
            .Map(post => post.Message.Embeds.Single().Description ?? "");

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void ANonPositiveAmount_IsRefused(long xp) =>
        AwardRequest
            .Validate(Slash("Award"), new AwardInput(Call(), TheEarner, xp))
            .IsFail.ShouldBeTrue();

    [Fact]
    public void TheEntry_IsAnAward_ByTheModerator_AtTheCallsTime()
    {
        var entry = Request(50).Entry;

        entry.Guild.ShouldBe(Guild);
        entry.User.ShouldBe(Earner);
        entry.At.ShouldBe(At);
        entry.Amount.Value.ShouldBe(50);
        entry.By.ShouldBe(new ModeratorId(Moderator.Value));
    }

    [Fact]
    public async Task WithinALevel_PostsNothing_AndGrantsNothing()
    {
        this.TotalBefore(0);

        var reply = await this.Run(1).ShouldSucceed();

        reply.Embed.Description.ShouldBe($"<@{Earner}> has been awarded 1 xp.");
        this._env.GuildLog.Sent.ShouldBeEmpty();
        this._env.Discord.RoleChanges.ShouldBeEmpty();
        this.Adjusted.ShouldBe([$"{Some<object>("award")} {Some<object>(false)}"]);
    }

    [Fact]
    public async Task ReachingALevel_PostsTheLevelUp_GrantsTheReward_AndSaysTheLevel()
    {
        this._env.Settings.Has(Guild, RewardsOf(Reward(Bronze, 2)));
        this.TotalBefore(0);

        var reply = await this.Run(100).ShouldSucceed();

        reply.Embed.Description.ShouldBe($"<@{Earner}> has been awarded 100 xp.\nNow level 5.");
        reply
            .Log.Map(log => log.Message.Embeds.Single().Description ?? "")
            .ShouldBe(Some($"<@{Earner}> has been awarded 100 xp by <@{Moderator}>."));
        this.Posts(GuildLogType.Leveling).ShouldBe([$"<@{Earner}> has leveled to level 5."]);
        this._env.Discord.RoleChanges.Single().Role.ShouldBe(Bronze);
        this.Adjusted.ShouldBe([$"{Some<object>("award")} {Some<object>(true)}"]);
    }

    /// <summary>A reward already due before the award is given too: the award gives what the new total is due.</summary>
    [Fact]
    public async Task ARewardDueBeforeTheAward_IsGiven_EvenWithoutALevelUp()
    {
        this._env.Settings.Has(Guild, RewardsOf(Reward(Bronze, 2)));
        this.TotalBefore(30);

        await this.Run(1).ShouldSucceed();

        this._env.Discord.RoleChanges.Single().Role.ShouldBe(Bronze);
        this.Posts(GuildLogType.Leveling).ShouldBeEmpty();
    }

    [Fact]
    public async Task ARewardThatFails_IsNamed_AndTheAwardStillSucceeds()
    {
        this._env.Settings.Has(Guild, RewardsOf(Reward(Bronze, 2), Reward(Above, 3)));
        this._env.Discord.Fails("Discord.GrantRole", Error.New("400 Bad Request"), 1);
        this.TotalBefore(0);

        var reply = await this.Run(100).ShouldSucceed();

        reply.Embed.Description.ShouldBe(
            $"<@{Earner}> has been awarded 100 xp.\nNow level 5.\nI couldn't give the reward roles <@&{Bronze}> <@&{Above}>."
        );
    }

    [Fact]
    public async Task UncheckableRewards_AreSaid_AndTheAwardStillSucceeds()
    {
        this._env.Settings.Fails<LevelRewards>(new Unavailable("down"));
        this.TotalBefore(0);

        var reply = await this.Run(100).ShouldSucceed();

        reply.Embed.Description!.ShouldEndWith(
            "Their rewards couldn't be checked; they'll get any that are due with their next earned XP."
        );
        this.Posts(GuildLogType.Leveling).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task AFailedLevelUpPost_DoesNotFailTheAward()
    {
        this._env.GuildLog.Fails = Error.New("log down");
        this.TotalBefore(0);

        (await this.Run(100).ShouldSucceed()).Embed.Description.ShouldStartWith(
            $"<@{Earner}> has been awarded 100 xp."
        );
    }

    [Fact]
    public async Task ACollision_IsRefused_AndNothingElseHappens()
    {
        this._env.Settings.Has(Guild, RewardsOf(Reward(Bronze, 2)));
        this.TotalBefore(0, false);

        (await this.Run(100))
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe(AwardXp<GrimoireRuntime>.Collided);
        this._env.GuildLog.Sent.ShouldBeEmpty();
        this._env.Discord.RoleChanges.ShouldBeEmpty();
        this.Adjusted.ShouldBeEmpty();
    }

    [Fact]
    public async Task OneRoleNotGiven_IsNamedInTheSingular_AndLogged()
    {
        this._env.Settings.Has(Guild, RewardsOf(Reward(Bronze, 2)));
        this._env.Discord.Fails("Discord.GrantRole", Error.New("400 Bad Request"), 1);
        this.TotalBefore(0);

        var reply = await this.Run(100).ShouldSucceed();

        reply.Embed.Description!.ShouldEndWith($"I couldn't give the reward role <@&{Bronze}>.");
        this._env.Log.Entries.ShouldContain(entry =>
            entry.Template == "Could not give reward role {RoleId} for an award: {Failure}"
        );
    }

    [Fact]
    public async Task UncheckableRewards_AreLogged()
    {
        this._env.Settings.Fails<LevelRewards>(new Unavailable("down"));
        this.TotalBefore(0);

        await this.Run(1).ShouldSucceed();

        this._env.Log.Entries.ShouldContain(entry =>
            entry.Template == "Could not check the rewards of an award: {Failure}"
        );
    }

    [Fact]
    public async Task AFailedLevelUpPost_IsLogged()
    {
        this._env.GuildLog.Fails = Error.New("log down");
        this.TotalBefore(0);

        await this.Run(100).ShouldSucceed();

        this._env.Log.Entries.ShouldContain(entry =>
            entry.Template == "Could not post the level-up of an award: {Failure}"
        );
    }

    [Fact]
    public async Task UnreadableLevelingSettings_FailBeforeTheWrite()
    {
        this._env.Settings.Fails<LevelingConfig>(new Unavailable("down"));

        (await this.Run(100)).ShouldFail().ShouldBeOfType<Unavailable>();
        this._env.Database.Calls.ShouldBeEmpty();
    }
}
