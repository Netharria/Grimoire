// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Leveling.Rewards;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Structs;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Features.Leveling.LevelingFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Leveling.Rewards;

/// <summary><c>/Rewards Add</c>: what it refuses, and what it says it did.</summary>
public sealed class AddRewardRequestTests
{
    private static readonly RoleSnapshot _bronze = Roles.Single(role => role.Id == Bronze);

    private readonly TestEnv _env = new();

    /// <summary>The moderator at 20, with Manage Roles.</summary>
    private static MemberSnapshot RoleManager => TheModerator with { Permissions = ManageRoles };

    private static ModeratorCallInput CallWith(MemberSnapshot invoker, MemberSnapshot bot) =>
        new(new ActingMembers(invoker, bot, Owner), GuildName);

    private static Validation<Error, AddRewardRequest> Request(
        RoleSnapshot? role = null,
        int level = 5,
        string? message = null,
        MemberSnapshot? bot = null,
        MemberSnapshot? invoker = null
    ) =>
        AddRewardRequest.Validate(
            Slash("Rewards Add"),
            new AddRewardInput(
                CallWith(invoker ?? RoleManager, bot ?? Bot),
                role ?? _bronze,
                level,
                message
            )
        );

    private static Seq<string> Refusals(Validation<Error, AddRewardRequest> request) =>
        request.ShouldFail().AsIterable().Map(error => error.Message).ToSeq();

    [Fact]
    public void AGrantableRole_AtALevel_WithAMessage_IsARequest()
    {
        var request = Request(message: "Well done").ShouldSucceed();

        request.Reward.ShouldBe(Reward(Bronze, 5, "Well done"));
        request.Call.Guild.ShouldBe(Guild);
    }

    [Fact]
    public void Everyone_IsRefused() =>
        Refusals(Request(Roles.Single(role => role.Id == Everyone)))
            .ShouldBe(["@everyone can't be a reward: every member already has it."]);

    [Fact]
    public void WithoutManageRoles_TheRoleIsRefused() =>
        Refusals(Request(bot: Bot with { Permissions = DiscordPermissions.None }))
            .ShouldBe([$"I can't give <@&{Bronze}>: I don't have **Manage Roles**."]);

    [Fact]
    public void AManagedRole_IsRefused() =>
        Refusals(Request(Roles.Single(role => role.Id == Managed)))
            .ShouldBe([
                "That role is managed by an integration, such as a bot or Server Booster, so it can't be given out.",
            ]);

    [Fact]
    public void ARoleAtOrAboveTheBot_IsRefused() =>
        Refusals(Request(Roles.Single(role => role.Id == Above), invoker: TheOwner))
            .ShouldBe([
                "someone will not be able to apply this reward role because the role has the same or a higher rank than it does.",
            ]);

    [Fact]
    public void AnInvokerWithoutManageRoles_IsRefused() =>
        Refusals(Request(invoker: TheModerator))
            .ShouldBe([
                $"You need **Manage Roles** to choose a role I give out, such as <@&{Bronze}>.",
            ]);

    [Fact]
    public void ARoleAtOrAboveTheInvoker_IsRefused() =>
        Refusals(Request(invoker: RoleManager with { TopRolePosition = 10 }))
            .ShouldBe([$"<@&{Bronze}> is at or above your highest role, so you can't choose it."]);

    [Fact]
    public void ARoleAboveTheInvokerAndTheBot_GivesBothRefusals() =>
        Refusals(Request(Roles.Single(role => role.Id == Above)))
            .ShouldBe([
                $"<@&{Above}> is at or above your highest role, so you can't choose it.",
                "someone will not be able to apply this reward role because the role has the same or a higher rank than it does.",
            ]);

    [Fact]
    public void LevelZero_IsRefused() =>
        Refusals(Request(level: 0)).ShouldBe(["Level must be at least 1."]);

    [Fact]
    public void LevelZeroForEveryone_GivesBothRefusals() =>
        Refusals(Request(Roles.Single(role => role.Id == Everyone), 0))
            .ShouldBe([
                "@everyone can't be a reward: every member already has it.",
                "Level must be at least 1.",
            ]);

    [Fact]
    public async Task ANewReward_IsStored_Replied_AndLogged()
    {
        var reply = await this
            ._env.Run(AddReward<CommandRuntime>.Run(Request().ShouldSucceed()))
            .ShouldSucceed();

        this._env.Settings.Versions<LevelRewards>(Guild)
            .Last()
            .Document.Entries.ShouldBe([Reward(Bronze, 5)]);
        reply.Embed.Description.ShouldBe($"<@&{Bronze}> is now a reward at level 5.");
        reply
            .Log.ShouldBeSome()
            .Message.Embeds.Single()
            .Description.ShouldBe(
                $"<@{Moderator.Value}> added <@&{Bronze}> as a reward at level 5."
            );
    }

    [Fact]
    public async Task TheSameReward_IsUnchanged_AndNotLogged()
    {
        this._env.Settings.Has(Guild, RewardsOf(Reward(Bronze, 5)));

        var reply = await this
            ._env.Run(AddReward<CommandRuntime>.Run(Request().ShouldSucceed()))
            .ShouldSucceed();

        reply.Embed.Description.ShouldBe($"<@&{Bronze}> is already a reward at level 5.");
        reply.Log.IsNone.ShouldBeTrue();
    }

    private static AddReply Describe(Write<RewardChange> write) =>
        AddReward.Describe(write, "@role", "@mod", Level.FromDatabase(5));

    [Fact]
    public void ANewReward_IsAdded() =>
        Describe(new Write<RewardChange>.Saved(new RewardChange.Added()))
            .ShouldBe(
                new AddReply(
                    GrimoireColor.Green,
                    "@role is now a reward at level 5.",
                    "@mod added @role as a reward at level 5."
                )
            );

    /// <summary>Rewards are only ever granted, and the reply says members who have the role keep it.</summary>
    [Fact]
    public void AMovedReward_SaysFromWhere_AndThatMembersKeepIt() =>
        Describe(new Write<RewardChange>.Saved(new RewardChange.Moved(Level.FromDatabase(3))))
            .ShouldBe(
                new AddReply(
                    GrimoireColor.Green,
                    "@role moved from level 3 to level 5. Members who already have it keep it.",
                    "@mod moved the @role reward from level 3 to level 5."
                )
            );

    [Fact]
    public void ANewMessage_IsAMessageChange() =>
        Describe(new Write<RewardChange>.Saved(new RewardChange.MessageChanged()))
            .ShouldBe(
                new AddReply(
                    GrimoireColor.Green,
                    "Updated the message for the @role reward (level 5).",
                    "@mod updated the message for the @role reward (level 5)."
                )
            );

    [Fact]
    public void TheRewardAlreadySet_IsYellow_AndNotLogged()
    {
        var expected = new AddReply(
            GrimoireColor.Yellow,
            "@role is already a reward at level 5.",
            None
        );

        Describe(new Write<RewardChange>.Unchanged()).ShouldBe(expected);
        Describe(new Write<RewardChange>.Saved(new RewardChange.Unchanged())).ShouldBe(expected);
    }
}

/// <summary><c>/Rewards Remove</c> and <c>/Rewards View</c>.</summary>
public sealed class RemoveAndViewRewardsTests
{
    private readonly TestEnv _env = new();

    private static ModeratorCall Call =>
        ModeratorCall.Of(Slash("Rewards Remove"), Call()).ShouldSucceed();

    [Fact]
    public async Task ARemovedReward_IsReplied_AndLogged()
    {
        this._env.Settings.Has(Guild, RewardsOf(Reward(Bronze, 5), Reward(Silver, 6)));

        var reply = await this
            ._env.Run(RemoveReward<CommandRuntime>.Run(new RemoveRewardRequest(Call, Bronze)))
            .ShouldSucceed();

        this._env.Settings.Versions<LevelRewards>(Guild)
            .Last()
            .Document.Entries.ShouldBe([Reward(Silver, 6)]);
        reply.Embed.Description.ShouldBe($"<@{Moderator.Value}> removed <@&{Bronze}> reward");
        reply.Log.ShouldBeSome();
    }

    [Fact]
    public async Task ARoleThatIsNotAReward_IsRefused() =>
        (
            await this._env.Run(
                RemoveReward<CommandRuntime>.Run(new RemoveRewardRequest(Call, Bronze))
            )
        )
            .ShouldFail()
            .ShouldBeOfType<NotFound>()
            .Message.ShouldBe($"Did not find a saved reward for <@&{Bronze}>.");

    [Fact]
    public void NoRewards_SaysSo() =>
        ViewRewards
            .Render(LevelRewards.Empty)
            .Embed.Description.ShouldBe("This server does not have any rewards.");

    [Fact]
    public void RewardsAtOneLevel_AreListed_ByRoleId() =>
        ViewRewards
            .Render(RewardsOf(Reward(Silver, 5), Reward(Bronze, 5)))
            .Embed.Description.ShouldBe($"Level:5 Role:<@&{Bronze}>\nLevel:5 Role:<@&{Silver}>");

    [Fact]
    public void EachReward_IsALine_ByLevel_WithItsMessageWhole() =>
        ViewRewards
            .Render(RewardsOf(Reward(Silver, 6, "Well **done**"), Reward(Bronze, 5)))
            .Embed.Description.ShouldBe(
                $"Level:5 Role:<@&{Bronze}>\nLevel:6 Role:<@&{Silver}> Reward Message: Well **done**"
            );
}
