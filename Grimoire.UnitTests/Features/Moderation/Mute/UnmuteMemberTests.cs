// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Mute;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Structs;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.ModerationFixture;
using static Grimoire.UnitTests.Features.Moderation.Mute.MuteFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Moderation.Mute;

/// <summary>What /Unmute does in each case of a mute and the member's role.</summary>
public sealed class UnmuteCaseTests
{
    private static readonly Grimoire.Domain.Mute _mute = AMute(
        new ItemState.Active(At),
        At.AddHours(1)
    );

    [Fact]
    public void NoMute_NoMember_IsNotMuted() =>
        UnmuteCase.Of(None, None, Some(MuteRole)).ShouldBeOfType<UnmuteCase.NotMuted>();

    [Fact]
    public void NoMute_AMemberWithoutTheRole_IsNotMuted() =>
        UnmuteCase
            .Of(None, Some(Muted(false)), Some(MuteRole))
            .ShouldBeOfType<UnmuteCase.NotMuted>();

    [Fact]
    public void NoMute_NoRole_IsNotMuted() =>
        UnmuteCase.Of(None, Some(Muted()), None).ShouldBeOfType<UnmuteCase.NotMuted>();

    /// <summary>A role added by hand still comes off.</summary>
    [Fact]
    public void NoMute_AMemberHoldingTheRole_TakesItOff() =>
        UnmuteCase
            .Of(None, Some(Muted()), Some(MuteRole))
            .ShouldBeOfType<UnmuteCase.RoleToTakeOff>()
            .Mute.IsNone.ShouldBeTrue();

    [Fact]
    public void AMute_AMemberHoldingTheRole_TakesItOff_AndEndsIt() =>
        UnmuteCase
            .Of(_mute, Some(Muted()), Some(MuteRole))
            .ShouldBeOfType<UnmuteCase.RoleToTakeOff>()
            .Mute.ShouldBeSome()
            .ShouldBe(_mute);

    [Fact]
    public void AMute_AMemberWithoutTheRole_EndsOnlyTheRecord() =>
        UnmuteCase
            .Of(_mute, Some(Muted(false)), Some(MuteRole))
            .ShouldBeOfType<UnmuteCase.RecordOnly>();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AMute_AnAbsentMember_EndsOnlyTheRecord(bool roleExists) =>
        UnmuteCase
            .Of(_mute, None, roleExists ? Some(MuteRole) : None)
            .ShouldBeOfType<UnmuteCase.RecordOnly>();

    [Fact]
    public void AMute_AMember_NoRoleLeft_IsExplained() =>
        UnmuteCase.Of(_mute, Some(Muted()), None).ShouldBeOfType<UnmuteCase.NoRoleLeft>();

    private static Grimoire.Domain.Mute Stranded(RoleId role) =>
        AMute(new ItemState.Expired(At.AddHours(1)), At.AddHours(1), role) with
        {
            Retry = new OutboxRetry(0, None, Some(ItemFailure.BotRemoved)),
        };

    [Fact]
    public void AStrandedMutesRole_TheMemberHolds_IsTheRecordedRole() =>
        UnmuteCase.HeldStrandedRole(Stranded(MuteRole), Some(Muted())).ShouldBe(Some(MuteRole));

    [Fact]
    public void AStrandedMutesRole_TheMemberDoesNotHold_IsNone() =>
        UnmuteCase.HeldStrandedRole(Stranded(new RoleId(401)), Some(Muted())).IsNone.ShouldBeTrue();

    [Fact]
    public void NoStrandedMute_IsNone() =>
        UnmuteCase.HeldStrandedRole(None, Some(Muted())).IsNone.ShouldBeTrue();
}

/// <summary>The whole /Unmute effect.</summary>
public sealed class UnmuteMemberTests
{
    private const string Remove = "db Mutes.Remove";
    private readonly TestEnv _env = Env();

    private Task<Fin<Reply>> Unmute(
        Option<MemberSnapshot> target,
        Option<Grimoire.Domain.Mute> mute
    )
    {
        target.IfSome(member => this._env.Discord.Has(member));
        mute.IfSome(found => this._env.Database.Returns(MuteSql.InForceName, Row(found)));
        return this._env.Run(
            UnmuteMember<CommandRuntime>.Run(
                UnmuteRequest
                    .Validate(Slash("Unmute"), new UnmuteInput(Call(), User(Target)))
                    .ShouldSucceed()
            )
        );
    }

    private static Grimoire.Domain.Mute Active(RoleId? role = null) =>
        AMute(new ItemState.Active(At), At.AddHours(1), role);

    [Fact]
    public async Task AMutedMember_LosesTheRoleFirst_ThenTheMuteEnds()
    {
        var reply = await this.Unmute(Some(Muted()), Active()).ShouldSucceed();

        this._env.Journal.Entries.ShouldBe([
            ReadModeration,
            "db Mutes.InForce",
            GetMember,
            GetRole,
            Revoke,
            Remove,
            SendDm,
        ]);
        reply.Embed.Author!.Name.ShouldBe("Unmute");
        reply.Embed.Color!.Value.ShouldBe(GrimoireColor.Green);
        (Field(reply.Embed, "Moderator"), Field(reply.Embed, "Notified")).ShouldBe(
            ("<@30>", "By DM")
        );
        reply.Log.IsSome.ShouldBeTrue();
        this._env.Discord.RoleChanges.Single().Reason.ShouldBe(Some("Unmuted by mod"));
        (
            Parameter(this._env, MuteSql.RemoveName, "By"),
            Parameter(this._env, MuteSql.RemoveName, "At")
        ).ShouldBe((new ModeratorId(Moderator.Value), At));
        this._env.Discord.DirectMessages.Single()
            .Message.Embeds.Single()
            .Description.ShouldBe("You have been unmuted in **Test Server** by <@30>");
    }

    /// <summary>The mute stays, so the command can be run again.</summary>
    [Fact]
    public async Task ARefusedRevoke_EndsNothing()
    {
        this._env.Discord.Fails(
            "Discord.RevokeRole",
            FakeDiscord.MissingPermission(Guild, "Manage Roles")
        );

        (await this.Unmute(Some(Muted()), Active())).ShouldFail().ShouldBeOfType<Forbidden>();
        this._env.Journal.Entries.ShouldNotContain(Remove);
    }

    [Fact]
    public async Task SomeoneNotMuted_IsNotFound()
    {
        (await this.Unmute(Some(Muted(false)), None))
            .ShouldFail()
            .ShouldBeOfType<NotFound>()
            .Message.ShouldBe("<@40> is not muted.");
        this._env.Journal.Entries.ShouldNotContain(Revoke);
    }

    [Fact]
    public async Task ARoleWithNoRecord_IsTakenOff_AndNothingIsEnded()
    {
        await this.Unmute(Some(Muted()), None).ShouldSucceed();

        this._env.Journal.Entries.ShouldContain(Revoke);
        this._env.Journal.Entries.ShouldNotContain(Remove);
    }

    /// <summary>The recorded role, not the newly configured one.</summary>
    [Fact]
    public async Task TheRecordedRole_IsTheOneTakenOff()
    {
        var recorded = new RoleId(401);
        this._env.Discord.Has(TheMuteRole with { Id = recorded });

        await this.Unmute(Some(Member(Target, 10, more: (recorded, 40))), Active(recorded))
            .ShouldSucceed();

        this._env.Discord.RoleChanges.Single().Role.ShouldBe(recorded);
    }

    [Fact]
    public async Task ADeletedRecordedRole_FallsBackToTheConfiguredOne()
    {
        await this.Unmute(Some(Muted()), Active(new RoleId(401))).ShouldSucceed();

        this._env.Discord.RoleChanges.Single().Role.ShouldBe(MuteRole);
    }

    [Fact]
    public async Task NoRoleLeft_ClearsTheMute_AndExplains()
    {
        this._env.Settings.Has(Guild, new ModerationConfig());

        var reply = await this.Unmute(Some(Muted()), Active(new RoleId(401))).ShouldSucceed();

        this._env.Journal.Entries.ShouldContain(Remove);
        reply.Embed.Color!.Value.ShouldBe(GrimoireColor.Yellow);
        reply.Embed.Description.ShouldBe(UnmuteMember<CommandRuntime>.NoRoleLeftText);
    }

    [Fact]
    public async Task AnAbsentUsersWaitingMute_IsCancelled_WithoutADm()
    {
        var reply = await this.Unmute(None, AMute(new ItemState.Pending(), At.AddHours(1)))
            .ShouldSucceed();

        this._env.Journal.Entries.ShouldContain(Remove);
        this._env.Journal.Entries.ShouldNotContain(Revoke);
        Field(reply.Embed, "Notified").ShouldBe("No: they aren't in the server");
    }

    [Fact]
    public async Task AMemberWhoseRoleIsAlreadyOff_EndsOnlyTheRecord()
    {
        await this.Unmute(Some(Muted(false)), Active()).ShouldSucceed();

        this._env.Journal.Entries.ShouldContain(Remove);
        this._env.Journal.Entries.ShouldNotContain(Revoke);
    }

    /// <summary>A race with the expiry: nothing left to end counts as done.</summary>
    [Fact]
    public async Task ARemoveThatUpdatesNoRow_IsStillASuccess()
    {
        this._env.Database.Affects(MuteSql.RemoveName, 0);

        await this.Unmute(Some(Muted()), Active()).ShouldSucceed();
    }

    [Fact]
    public async Task AnUnmute_IsCounted_AndItsDmHasItsTitle()
    {
        await this.Unmute(Some(Muted()), Active()).ShouldSucceed();

        this._env.Telemetry.Counts.ShouldContain(count =>
            count.Counter == Counter.MuteTransitions
            && count.Tags.Find(MuteTelemetry.MuteTransition) == Some((object)"removed")
        );
        this._env.Discord.DirectMessages.Single()
            .Message.Embeds.Single()
            .Author!.Name.ShouldBe("Unmuted");
    }

    private Task<Fin<Reply>> UnmuteAfterStranded(MemberSnapshot target, RoleId strandedRole)
    {
        this._env.Database.Returns(
            MuteSql.LatestUnliftedName,
            Row(
                AMute(new ItemState.Expired(At), At, strandedRole) with
                {
                    Retry = new OutboxRetry(0, None, Some(ItemFailure.BotRemoved)),
                }
            )
        );
        return this.Unmute(Some(target), None);
    }

    /// <summary>The mute role changed while the bot was away: the role the stranded mute gave comes off.</summary>
    [Fact]
    public async Task AfterAMuteEndedWhileTheBotWasAway_TheRoleItGaveComesOff()
    {
        var old = new RoleId(401);
        this._env.Discord.Has(TheMuteRole with { Id = old });

        await this.UnmuteAfterStranded(Member(Target, 10, more: (old, 40)), old).ShouldSucceed();

        this._env.Discord.RoleChanges.Single().Role.ShouldBe(old);
        this._env.Journal.Entries.ShouldNotContain(Remove);
    }

    [Fact]
    public async Task AfterAMuteEndedWhileTheBotWasAway_ADeletedRole_FallsBackToTheConfiguredOne()
    {
        await this.UnmuteAfterStranded(Muted(), new RoleId(401)).ShouldSucceed();

        this._env.Discord.RoleChanges.Single().Role.ShouldBe(MuteRole);
    }

    [Fact]
    public async Task AfterAMuteEndedWhileTheBotWasAway_AMemberHoldingNeither_IsNotMuted() =>
        (await this.UnmuteAfterStranded(Muted(false), new RoleId(401)))
            .ShouldFail()
            .ShouldBeOfType<NotFound>();

    [Fact]
    public async Task AMuteInForce_NeverReadsTheStrandedOne()
    {
        await this.Unmute(Some(Muted()), Active()).ShouldSucceed();

        this._env.Journal.Entries.ShouldNotContain("db Mutes.LatestUnlifted");
    }
}
