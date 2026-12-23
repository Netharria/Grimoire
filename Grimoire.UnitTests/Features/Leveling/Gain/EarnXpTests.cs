// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Leveling;
using Grimoire.Features.Leveling.Gain;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Domain.Values;
using Grimoire.UnitTests.Features.Moderation;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Features.Leveling.LevelingFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Leveling.Gain;

/// <summary>The <c>xp</c> step against the fake runtime.</summary>
public sealed class EarnXpTests
{
    private const string Earn = "db " + XpSql.EarnName;

    private readonly TestEnv _env = Seeded(new TestEnv());

    private Seq<string> Outcomes =>
        this
            ._env.Telemetry.Counts.Filter(count => count.Counter == Counter.XpGains)
            .Choose(count =>
                count.Tags.Find(LevelingTelemetry.XpOutcomeTag).Map(value => (string)value)
            );

    public static TheoryData<string> ExcludedTargets =>
        ["channel", "thread's parent", "member", "role"];

    private Task<Fin<Unit>> Run(MemberSnapshot? poster = null, ChannelId? channel = null) =>
        this._env.Run(EarnXp<GrimoireRuntime>.Run(Message(poster, channel), poster ?? TheEarner));

    private void TotalBefore(long before, bool earned = true) =>
        this._env.Database.Returns(XpSql.EarnName, new XpSql.Earning(before, earned));

    private Seq<string> Posts(GuildLogType type) =>
        this
            ._env.GuildLog.Sent.Filter(post => post.Type == type)
            .Map(post => post.Message.Embeds.Single().Description ?? "");

    private void Excluding(XpTarget target) =>
        this._env.Settings.Has(Guild, XpExclusions.Empty.Add([target]).Document);

    [Theory]
    [MemberData(nameof(ExcludedTargets))]
    public async Task AnExcludedMessage_ClaimsNothing_AndTouchesNoDatabase(string excluded)
    {
        var withRole = TheEarner with { Roles = [Bronze] };
        Excluding(
            excluded switch
            {
                "channel" => new XpTarget.Channel(General),
                "thread's parent" => new XpTarget.Channel(General),
                "member" => new XpTarget.Member(Earner),
                _ => new XpTarget.Role(Bronze),
            }
        );

        await Run(withRole, excluded == "thread's parent" ? ThreadChannel : General)
            .ShouldSucceed();

        this._env.Database.Calls.ShouldBeEmpty();
        this._env.XpCooldowns.Cooling.ShouldBe(0);
        Outcomes.ShouldBe(["excluded"]);
    }

    [Fact]
    public async Task ACategoryExclusion_CoversTheChannelsInIt_AndTheirThreads()
    {
        Excluding(new XpTarget.Channel(Category));

        await Run().ShouldSucceed();
        await Run(channel: ThreadChannel).ShouldSucceed();

        this._env.Database.Calls.ShouldBeEmpty();
        Outcomes.ShouldBe(["excluded", "excluded"]);
    }

    [Fact]
    public async Task AMessage_EarnsTheGuildsAmount_AtTheClocksTime_GuardedByTheTimeout()
    {
        this._env.Settings.Has(
            Guild,
            LevelingConfig.Empty with
            {
                XpGainAmount = XpGainAmount.Create(20).ShouldSucceed(),
                XpTimeout = XpTimeoutPeriod.Create(10).ShouldSucceed(),
            }
        );
        TotalBefore(0);

        await Run().ShouldSucceed();

        var parameters = this._env.Database.Calls.Single().Parameters!;
        ModerationFixture.Value(parameters, "Xp").ShouldBe(20L);
        ModerationFixture.Value(parameters, "Type").ShouldBe("Earned");
        ModerationFixture.Value(parameters, "At").ShouldBe(TestEnv.Start);
        ModerationFixture.Value(parameters, "CooledSince").ShouldBe(TestEnv.Start.AddMinutes(-10));
        Outcomes.ShouldBe(["level_up"]);
    }

    [Fact]
    public async Task ASecondMessage_WhileCooling_TouchesNoDatabase()
    {
        TotalBefore(0);
        await Run().ShouldSucceed();

        this._env.Clock.Advance(TimeSpan.FromMinutes(2));
        await Run().ShouldSucceed();

        this._env.Journal.Entries.Count(entry => entry == Earn).ShouldBe(1);
        Outcomes.ShouldBe(["earned", "cooling"]);
    }

    [Fact]
    public async Task AMessage_AfterTheCooldown_EarnsAgain()
    {
        TotalBefore(0);
        await Run().ShouldSucceed();

        this._env.Clock.Advance(XpTimeoutPeriod.Default.Value);
        await Run().ShouldSucceed();

        this._env.Journal.Entries.Count(entry => entry == Earn).ShouldBe(2);
    }

    /// <summary>After a restart the in-memory map is empty; the stored guard keeps the entry out.</summary>
    [Fact]
    public async Task TheStoredGuard_KeepsTheEntryOut_AndNothingIsPostedOrGranted()
    {
        this._env.Settings.Has(Guild, RewardsOf(Reward(Bronze, 1)));
        TotalBefore(14, false);

        await Run().ShouldSucceed();

        this._env.GuildLog.Sent.ShouldBeEmpty();
        this._env.Discord.RoleChanges.ShouldBeEmpty();
        Outcomes.ShouldBe(["cooling"]);
    }

    [Fact]
    public async Task CrossingALevel_PostsTheNewLevel_ToTheLevelUpLog()
    {
        TotalBefore(14);

        await Run().ShouldSucceed();

        Posts(GuildLogType.Leveling).ShouldBe([$"<@{Earner.Value}> has leveled to level 2."]);
        var post = this._env.GuildLog.Sent.Single().Message.Embeds.Single();
        post.Author!.Name.ShouldBe("someone");
        post.Footer!.Text.ShouldBe($"{Earner.Value}");
        Outcomes.ShouldBe(["level_up"]);
    }

    [Fact]
    public async Task JumpingSeveralLevels_PostsOnce_ForTheTopLevel()
    {
        this._env.Settings.Has(
            Guild,
            LevelingConfig.Empty with
            {
                XpGainAmount = XpGainAmount.Create(100).ShouldSucceed(),
            }
        );
        TotalBefore(0);

        await Run().ShouldSucceed();

        Posts(GuildLogType.Leveling).ShouldBe([$"<@{Earner.Value}> has leveled to level 5."]);
    }

    [Fact]
    public async Task StayingOnALevel_PostsNothing()
    {
        TotalBefore(15);

        await Run().ShouldSucceed();

        this._env.GuildLog.Sent.ShouldBeEmpty();
        Outcomes.ShouldBe(["earned"]);
    }

    /// <summary>A reward role removed by hand comes back on the next gain, with no level change.</summary>
    [Fact]
    public async Task EveryGain_GivesTheRewardsDue()
    {
        this._env.Settings.Has(Guild, RewardsOf(Reward(Bronze, 2)));
        TotalBefore(30);

        await Run().ShouldSucceed();

        this._env.Discord.RoleChanges.Single().Role.ShouldBe(Bronze);
        Posts(GuildLogType.Leveling).ShouldBeEmpty();
        Posts(GuildLogType.LevelRewards).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task ALevelUpThatEarnsAReward_PostsToBothLogs()
    {
        this._env.Settings.Has(Guild, RewardsOf(Reward(Bronze, 2)));
        TotalBefore(14);

        await Run().ShouldSucceed();

        this._env.GuildLog.Sent.Map(post => post.Type)
            .ShouldBe([GuildLogType.Leveling, GuildLogType.LevelRewards]);
    }

    [Fact]
    public async Task WithTheLogsOff_TheXpIsStillEarned_AndNothingIsPosted()
    {
        this._env.GuildLog.Logged = false;
        TotalBefore(14);

        await Run().ShouldSucceed();

        this._env.Journal.Entries.ShouldContain(Earn);
        this._env.GuildLog.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task AFailedEarn_FailsTheStep_WithItsError()
    {
        this._env.Database.Fails(XpSql.EarnName, new Unavailable("down"));

        (await Run()).ShouldFail().ShouldBeOfType<Unavailable>();

        this._env.GuildLog.Sent.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(0, 15, true)]
    [InlineData(15, 22, false)]
    public void TheOutcome_IsALevelUp_OnlyWhenALevelIsReached(
        long before,
        long after,
        bool levelUp
    ) =>
        EarnXp
            .Outcome(
                new LevelCurve(LevelScalingBase.Default, LevelScalingModifier.Default),
                XpTotal.FromSum(before),
                XpTotal.FromSum(after)
            )
            .ShouldBe(levelUp ? XpOutcome.LevelUp : XpOutcome.Earned);
}
