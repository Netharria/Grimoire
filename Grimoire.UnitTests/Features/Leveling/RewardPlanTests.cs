// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Leveling;
using Grimoire.Features.Shared.GuildIssues;
using static Grimoire.UnitTests.Features.Leveling.LevelingFixture;

namespace Grimoire.UnitTests.Features.Leveling;

/// <summary>Which rewards are due, and what to do with each.</summary>
public sealed class RewardPlanTests
{
    private static readonly Level _five = Level.FromDatabase(5);

    [Fact]
    public void RewardsAtOrBelowTheLevel_AreDue_LowestFirst() =>
        RewardPlan
            .Due(RewardsOf(Reward(Gold, 5), Reward(Bronze, 2), Reward(Silver, 3)), _five, [])
            .Map(reward => reward.RoleId)
            .ShouldBe([Bronze, Silver, Gold]);

    [Fact]
    public void RewardsAtOneLevel_AreDue_ByRoleId() =>
        RewardPlan
            .Due(RewardsOf(Reward(Gold, 2), Reward(Bronze, 2), Reward(Silver, 2)), _five, [])
            .Map(reward => reward.RoleId)
            .ShouldBe([Bronze, Silver, Gold]);

    [Fact]
    public void ARewardAboveTheLevel_IsNotDueYet() =>
        RewardPlan
            .Due(RewardsOf(Reward(Bronze, 5), Reward(Silver, 6)), _five, [])
            .Map(reward => reward.RoleId)
            .ShouldBe([Bronze]);

    [Fact]
    public void ARoleTheMemberHolds_IsNotDue() =>
        RewardPlan
            .Due(RewardsOf(Reward(Bronze, 2), Reward(Silver, 3)), _five, [Bronze])
            .Map(reward => reward.RoleId)
            .ShouldBe([Silver]);

    [Fact]
    public void ARoleGrantedOutOfLevelOrder_IsNotDueAgain() =>
        RewardPlan.Due(RewardsOf(Reward(Bronze, 2)), _five, [Silver, Bronze]).ShouldBeEmpty();

    [Fact]
    public void ARoleTheBotCanGive_IsAGrant() =>
        RewardPlan
            .Of([Reward(Bronze, 2)], Layout())
            .Single()
            .ShouldBeOfType<RewardStep.Grant>()
            .Role.Name.ShouldBe("Bronze");

    [Fact]
    public void ADeletedRole_IsMissing() =>
        RewardPlan
            .Of([Reward(new RoleId(999), 2)], Layout())
            .Single()
            .ShouldBeOfType<RewardStep.Missing>();

    [Theory]
    [InlineData(nameof(RewardRefusal.Everyone))]
    [InlineData(nameof(RewardRefusal.Managed))]
    [InlineData(nameof(RewardRefusal.AtOrAboveBot))]
    public void ARoleTheBotCantGive_IsRefused_WithTheReason(string reason)
    {
        var refusal = Enum.Parse<RewardRefusal>(reason);
        var role = refusal switch
        {
            RewardRefusal.Everyone => Everyone,
            RewardRefusal.Managed => Managed,
            _ => Above,
        };

        RewardPlan
            .Of([Reward(role, 2)], Layout())
            .Single()
            .ShouldBeOfType<RewardStep.Refused>()
            .Reason.ShouldBe(refusal);
    }

    [Fact]
    public void WithoutManageRoles_EveryRewardIsRefused() =>
        RewardPlan
            .Of(
                [Reward(Bronze, 2), Reward(Silver, 3)],
                Layout(Bot with { Permissions = DiscordPermissions.None })
            )
            .ForAll(step => step is RewardStep.Refused { Reason: RewardRefusal.NoManageRoles })
            .ShouldBeTrue();

    [Fact]
    public void AnAdministratorBot_NeedsNoManageRoles() =>
        RewardPlan
            .Of(
                [Reward(Bronze, 2)],
                Layout(
                    Bot with
                    {
                        Permissions = new DiscordPermissions(DiscordPermission.Administrator),
                    }
                )
            )
            .Single()
            .ShouldBeOfType<RewardStep.Grant>();
}
