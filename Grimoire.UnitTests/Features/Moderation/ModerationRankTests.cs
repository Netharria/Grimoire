// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using Grimoire.Functional.Boundary;
using Grimoire.Features.Moderation;
using Grimoire.Functional.Discord;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;
using static Grimoire.UnitTests.Features.Moderation.ModerationFixture;

namespace Grimoire.UnitTests.Features.Moderation;

/// <summary>The pure rank check (MOD-2, spec 3.3 section 3.3). It replaces the integration rank theories.</summary>
public sealed class ModerationRankTests
{
    private const string BotRefusal = "I do not have permissions to ban that user.";
    private const string RankRefusal = "You can't ban someone ranked at or above you.";

    private static Fin<LanguageExt.Unit> Check(MemberSnapshot target, ActingMembers? acting = null) =>
        ModerationRank.Check(acting ?? Acting(), target, MuteRole, "ban");

    /// <summary>MOD-18 to MOD-20 and MOD-51, MOD-52: the bot's rule comes first, for every invoker.</summary>
    [Theory]
    [InlineData("owner")]
    [InlineData("level with the bot")]
    [InlineData("above the bot")]
    [InlineData("the bot")]
    public void ATargetTheBotCantOutrank_IsRefused_WithTheBotsMessage(string who)
    {
        var target = who switch
        {
            "owner" => TheOwner,
            "level with the bot" => Member(Target, 50),
            "above the bot" => Member(Target, 60),
            _ => TheBot
        };

        Check(target, Acting(TheOwner)).ShouldFail().ShouldBeOfType<Forbidden>().Message.ShouldBe(BotRefusal);
        Check(target).ShouldFail().ShouldBeOfType<Forbidden>().Message.ShouldBe(BotRefusal);
    }

    /// <summary>The owner may act on anyone the bot can (KI-01's exemption).</summary>
    [Fact]
    public void TheOwner_MayActOnAnyoneBelowTheBot() =>
        Check(Member(Target, 49), Acting(TheOwner)).ShouldSucceed();

    /// <summary>MOD-21, MOD-53: at or above the moderator is refused; below is allowed.</summary>
    [Theory]
    [InlineData(10, true)]
    [InlineData(19, true)]
    [InlineData(20, false)]
    [InlineData(30, false)]
    public void AModerator_MayActOnlyBelowThemselves(int targetTop, bool allowed)
    {
        var result = Check(Member(Target, targetTop));

        if (allowed)
            result.ShouldSucceed();
        else
            result.ShouldFail().ShouldBeOfType<Forbidden>().Message.ShouldBe(RankRefusal);
    }

    [Fact]
    public void ATargetWithNoRoles_RanksZero() => Check(Member(Target, 0)).ShouldSucceed();

    /// <summary>KI-01: the mute role, high as it often sits, doesn't protect the muted from the moderator.</summary>
    [Fact]
    public void TheMuteRole_DoesNotCountTowardsTheTargetsRank() =>
        Check(Member(Target, 10, more: (MuteRole, 40))).ShouldSucceed();

    /// <summary>The bot's rule uses the whole hierarchy, the mute role included, as Discord does.</summary>
    [Fact]
    public void TheMuteRole_StillCountsForTheBot() =>
        Check(Member(Target, 10, more: (MuteRole, 55))).ShouldFail().Message.ShouldBe(BotRefusal);

    [Fact]
    public void TheRefusals_CarryNoBotRefusal_SoNoGuildIssue() =>
        Check(Member(Target, 30)).ShouldFail().ShouldBeOfType<Forbidden>().Refusal.IsNone.ShouldBeTrue();

    [Fact]
    public void TheVerb_IsTheCallers() =>
        ModerationRank.Check(Acting(), Member(Target, 30), MuteRole, "kick").ShouldFail().Message
            .ShouldBe("You can't kick someone ranked at or above you.");
}

/// <summary>The member's rank without one role (spec 3.3, section 3.3).</summary>
public sealed class MemberSnapshotRankTests
{
    [Fact]
    public void Rank_IsTheHighestRole() =>
        Member(Target, 10, more: (new RoleId(1), 5)).Rank(None).ShouldBe(10);

    [Fact]
    public void Rank_LeavesTheIgnoredRoleOut() =>
        Member(Target, 10, more: (MuteRole, 40)).Rank(MuteRole).ShouldBe(10);

    [Fact]
    public void Rank_WithNoRoles_IsZero() => Member(Target, 0).Rank(MuteRole).ShouldBe(0);

    [Fact]
    public void Rank_WithOnlyTheIgnoredRole_IsZero() =>
        Member(Target, 0, more: (MuteRole, 40)).Rank(MuteRole).ShouldBe(0);
}
