// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Leveling;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using Microsoft.Extensions.Logging;
using static Grimoire.UnitTests.Features.Leveling.LevelingFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Leveling;

/// <summary>Giving a member the rewards they're due, against the fake runtime.</summary>
public sealed class GrantRewardsTests
{
    private readonly TestEnv _env = Seeded(new TestEnv());

    private Seq<RoleId> Granted =>
        this
            ._env.Discord.RoleChanges.Filter(change => change.Kind == "grant")
            .Map(change => change.Role);

    private Seq<string> Results =>
        this
            ._env.Telemetry.Counts.Filter(count => count.Counter == Counter.XpRewardResults)
            .Choose(count =>
                count.Tags.Find(LevelingTelemetry.XpRewardResult).Map(value => (string)value)
            );

    private Task<Fin<Unit>> Run(int level, MemberSnapshot? member = null) =>
        this._env.Run(
            GrantRewards<GrimoireRuntime>.Run(
                member ?? TheEarner,
                GuildName,
                Level.FromDatabase(level),
                At
            )
        );

    private Seq<string> Posts(GuildLogType type) =>
        this
            ._env.GuildLog.Sent.Filter(post => post.Type == type)
            .Map(post => post.Message.Embeds.Single().Description ?? "");

    [Fact]
    public async Task NothingDue_MakesNoDiscordCall()
    {
        this._env.Settings.Has(Guild, RewardsOf(Reward(Bronze, 5)));

        await this.Run(4).ShouldSucceed();

        this._env.Journal.Entries.ShouldNotContain(entry =>
            entry.StartsWith("discord", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task TwoRewards_AreBothGranted_AndPostedInOneLine_ToTheRewardLog()
    {
        this._env.Settings.Has(Guild, RewardsOf(Reward(Bronze, 2), Reward(Silver, 3)));

        await this.Run(3).ShouldSucceed();

        this.Granted.ShouldBe([Bronze, Silver]);
        this.Posts(GuildLogType.LevelRewards)
            .ShouldBe([$"<@{Earner.Value}> has earned <@&{Bronze}> <@&{Silver}>"]);
        this.Posts(GuildLogType.Leveling).ShouldBeEmpty();
        this._env.Discord.RoleChanges.ShouldAllBe(change =>
            change.Reason == Some(GrantRewards<GrimoireRuntime>.Reason)
        );
    }

    [Fact]
    public async Task ARewardTheMemberHolds_IsNotGrantedOrPostedAgain()
    {
        this._env.Settings.Has(Guild, RewardsOf(Reward(Bronze, 2)));

        await this.Run(3, TheEarner with { Roles = [Bronze] }).ShouldSucceed();

        this.Granted.ShouldBeEmpty();
        this._env.GuildLog.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task ARefusedReward_IsReported_AndDoesNotStopTheOthers()
    {
        this._env.Settings.Has(
            Guild,
            RewardsOf(Reward(Everyone, 2), Reward(Above, 3), Reward(Bronze, 4))
        );

        await this.Run(4).ShouldSucceed();

        this.Granted.ShouldBe([Bronze]);
        this._env.GuildIssues.Reported.Single().Code.ShouldBe("leveling.reward-roles-forbidden");
        this.Results.ShouldBe(["refused", "refused", "granted"]);
    }

    /// <summary>One reward Discord refuses with a 400 doesn't stop the rest; the step fails once they're done.</summary>
    [Fact]
    public async Task AFailedGrant_StillGrantsDmsAndPostsTheOthers_ThenFailsTheStep()
    {
        this._env.Settings.Has(Guild, RewardsOf(Reward(Bronze, 2), Reward(Silver, 3, "Well done")));
        this._env.Discord.Fails("Discord.GrantRole", Error.New("400 Bad Request"), 1);

        (await this.Run(3)).ShouldFail().Message.ShouldBe("400 Bad Request");

        this.Granted.ShouldBe([Silver]);
        this.Results.ShouldBe(["failed", "granted"]);
        this._env.Discord.DirectMessages.Single().User.ShouldBe(Earner);
        this.Posts(GuildLogType.LevelRewards)
            .ShouldBe([$"<@{Earner.Value}> has earned <@&{Silver}>"]);
    }

    /// <summary>The reward post names the member in its title and footer; the span counts only the roles granted.</summary>
    [Fact]
    public async Task ThePost_NamesTheMember_AndTheSpan_CountsOnlyTheGrants()
    {
        this._env.Settings.Has(
            Guild,
            RewardsOf(Reward(Bronze, 2), Reward(Silver, 3), Reward(Gold, 3))
        );
        this._env.Discord.Fails("Discord.GrantRole", new NotFound("Unknown Role"), 1);

        await this
            ._env.Run(
                Telemetry<GrimoireRuntime>.Span(
                    Operation.Event("probe", None),
                    GrantRewards<GrimoireRuntime>.Run(
                        TheEarner,
                        GuildName,
                        Level.FromDatabase(3),
                        At
                    )
                )
            )
            .ShouldSucceed();

        var post = this
            ._env.GuildLog.Sent.Single(sent => sent.Type == GuildLogType.LevelRewards)
            .Message.Embeds.Single();
        post.Footer!.Text.ShouldBe($"{Earner.Value}");
        this._env.Telemetry.Spans.Last()
            .Tagged.Find(LevelingTelemetry.XpRewards)
            .ShouldBe(Some((object)2L));
    }

    [Fact]
    public async Task NoRewardGranted_TagsNoCount()
    {
        this._env.Settings.Has(Guild, RewardsOf(Reward(Bronze, 2)));
        this._env.Discord.Fails("Discord.GrantRole", new NotFound("Unknown Role"), 1);

        await this
            ._env.Run(
                Telemetry<GrimoireRuntime>.Span(
                    Operation.Event("probe", None),
                    GrantRewards<GrimoireRuntime>.Run(
                        TheEarner,
                        GuildName,
                        Level.FromDatabase(3),
                        At
                    )
                )
            )
            .ShouldSucceed();

        this._env.Telemetry.Spans.Last()
            .Tagged.Find(LevelingTelemetry.XpRewards)
            .IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task AGrantDiscordCannotFind_CountsAsMissing_AndDoesNotFail()
    {
        this._env.Settings.Has(Guild, RewardsOf(Reward(Bronze, 2), Reward(Silver, 3)));
        this._env.Discord.Fails("Discord.GrantRole", new NotFound("Unknown Role"), 1);

        await this.Run(3).ShouldSucceed();

        this.Granted.ShouldBe([Silver]);
        this.Results.ShouldBe(["missing", "granted"]);
    }

    [Fact]
    public async Task AGrantDiscordForbids_IsReportedAsARefusal()
    {
        this._env.Settings.Has(Guild, RewardsOf(Reward(Bronze, 2)));
        this._env.Discord.Fails(
            "Discord.GrantRole",
            FakeDiscord.MissingPermission(Guild, "Manage Roles")
        );

        await this.Run(3).ShouldSucceed();

        this._env.GuildIssues.Reported.Single().Code.ShouldBe("leveling.reward-roles-forbidden");
        this._env.GuildLog.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task ARoleDeletedSinceItWasSet_IsSkipped_AndTheOthersGranted()
    {
        this._env.Settings.Has(Guild, RewardsOf(Reward(new RoleId(999), 2), Reward(Bronze, 3)));

        await this.Run(3).ShouldSucceed();

        this.Granted.ShouldBe([Bronze]);
        this._env.GuildIssues.Reported.ShouldBeEmpty();
    }

    [Fact]
    public async Task ARewardWithAMessage_IsDmed_WithTheServersNameAndIcon()
    {
        this._env.Settings.Has(Guild, RewardsOf(Reward(Bronze, 2, @"Line one\nLine two \d")));

        await this.Run(2).ShouldSucceed();

        var dm = this._env.Discord.DirectMessages.Single().Message.Embeds.Single();
        dm.Author!.Name.ShouldBe("Congratulations on earning Bronze!");
        dm.Footer!.Text.ShouldBe($"Message from the moderators of {GuildName}.");
        dm.Description.ShouldBe("Line one\nLine two \\d");
    }

    [Fact]
    public async Task ARewardWithoutAMessage_IsGranted_WithoutADm()
    {
        this._env.Settings.Has(Guild, RewardsOf(Reward(Bronze, 2)));

        await this.Run(2).ShouldSucceed();

        this.Granted.ShouldBe([Bronze]);
        this._env.Discord.DirectMessages.ShouldBeEmpty();
    }

    [Fact]
    public async Task ClosedDms_AreLoggedAsInformation_AndDoNotFail()
    {
        this._env.Settings.Has(Guild, RewardsOf(Reward(Bronze, 2, "Well done")));
        this._env.Discord.Fails(
            "Discord.SendDirectMessage",
            new Forbidden("Cannot send messages to this user")
        );

        await this.Run(2).ShouldSucceed();

        this.Granted.ShouldBe([Bronze]);
        this._env.Log.Entries.ShouldContain(entry =>
            entry.Level == LogLevel.Information
            && entry.Template.StartsWith("Could not send the level reward")
        );
        this.Posts(GuildLogType.LevelRewards).ShouldHaveSingleItem();
        this.Results.ShouldBe(["granted", "dm_failed"]);
    }
}
