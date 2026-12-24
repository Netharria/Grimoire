// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Mute;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.ModerationFixture;
using static Grimoire.UnitTests.Features.Moderation.Mute.MuteFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Moderation.Mute;

/// <summary>The pure input checks of /Mute and /Unmute.</summary>
public sealed class MuteRequestTests
{
    private static Validation<Error, MuteRequest> Mute(
        UserId target,
        int amount = 5,
        string? reason = null,
        string unit = "m"
    ) =>
        MuteRequest.Validate(
            Slash("Mute"),
            new MuteInput(Call(), User(target), $"{amount}{unit}", reason)
        );

    [Fact]
    public void AValidMute_KeepsEverything_AtTheInvocationsTime()
    {
        var request = Mute(Target, 5, "spam").ShouldSucceed();

        (
            request.Call.Guild,
            request.Call.GuildName,
            request.Call.Acting.Moderator,
            request.Target.Id,
            request.Call.At
        ).ShouldBe((Guild, GuildName, new ModeratorId(Moderator.Value), Target, At));
        request.Duration.ToString().ShouldBe("5 Minutes");
        request.Reason.ShouldBeSome().Value.ShouldBe("spam");
    }

    [Fact]
    public void MutingYourself_IsRefused() =>
        Mute(Moderator)
            .ShouldFail()
            .ShouldBeOfType<Invalid>()
            .Message.ShouldBe("You can't mute yourself.");

    [Theory]
    [InlineData(0)]
    [InlineData(36_501)]
    public void ADurationOutOfBounds_IsRefused(int amount) =>
        Mute(Target, amount).ShouldFail().ShouldBeOfType<Invalid>();

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void ABlankReason_IsNone(string? reason) =>
        Mute(Target, reason: reason).ShouldSucceed().Reason.IsNone.ShouldBeTrue();

    [Fact]
    public void TheReason_IsTrimmed() =>
        Mute(Target, reason: "  spam ")
            .ShouldSucceed()
            .Reason.ShouldBeSome()
            .Value.ShouldBe("spam");

    [Fact]
    public void AReasonOver1000_IsRefused() =>
        Mute(Target, reason: new string('a', 1001)).ShouldFail();

    [Fact]
    public void EveryProblem_IsReported() =>
        Mute(Moderator, 0, new string('a', 1001)).ShouldFail().AsIterable().Count().ShouldBe(3);

    [Fact]
    public void TheTime_IsTruncatedToTheMicrosecond() =>
        MuteRequest
            .Validate(
                Slash("Mute") with
                {
                    CreatedAt = At.AddTicks(3),
                },
                new MuteInput(Call(), User(Target), "1m", null)
            )
            .ShouldSucceed()
            .Call.At.ShouldBe(At);

    [Fact]
    public void OutsideAGuild_IsRefused() =>
        MuteRequest
            .Validate(
                Slash("Mute") with
                {
                    Guild = None,
                },
                new MuteInput(Call(), User(Target), "1m", null)
            )
            .ShouldFail()
            .Message.ShouldBe("This command can only be used in a server.");

    [Fact]
    public void AnUnmute_NeedsOnlyTheGuild()
    {
        var request = UnmuteRequest
            .Validate(Slash("Unmute"), new UnmuteInput(Call(), User(Target)))
            .ShouldSucceed();
        (
            request.Call.Guild,
            request.Call.Acting.Moderator,
            request.Call.Acting.ModeratorName,
            request.Target.Id,
            request.Call.At
        ).ShouldBe((Guild, new ModeratorId(Moderator.Value), "mod", Target, At));
    }

    [Fact]
    public void AnUnmute_OutsideAGuild_IsRefused() =>
        UnmuteRequest
            .Validate(Slash("Unmute") with { Guild = None }, new UnmuteInput(Call(), User(Target)))
            .ShouldFail();
}

/// <summary>The whole /Mute effect.</summary>
public sealed class MuteMemberTests
{
    private const string Insert = "db Sins.Insert";
    private const string Replace = "db Mutes.ReplaceInForce";
    private const string InsertMute = "db Mutes.InsertPending";
    private const string Activate = "db Mutes.Activate";

    private readonly TestEnv _env = Env();

    public static TheoryData<Error, string> GrantFailures =>
        new()
        {
            {
                FakeDiscord.Outage(),
                "Queued: Discord didn't answer. I'll keep trying until the mute ends."
            },
            {
                FakeDiscord.MissingPermission(Guild, "Manage Roles"),
                "Queued: I'm not allowed to change the mute role. I'll keep trying until the mute ends."
            },
        };

    private Task<Fin<Reply>> Mute(
        Option<MemberSnapshot> target,
        string? reason = "spam",
        UserId? user = null
    )
    {
        target.IfSome(member => this._env.Discord.Has(member));
        var request = MuteRequest
            .Validate(
                Slash("Mute"),
                new MuteInput(
                    Call(),
                    target.Match(member => member.User, () => User(user ?? Target)),
                    "10m",
                    reason
                )
            )
            .ShouldSucceed();
        return this._env.Run(MuteMember<CommandRuntime>.Run(request));
    }

    [Fact]
    public async Task AMember_IsChecked_Recorded_Muted_Dmed_ThenReplied()
    {
        var reply = (await this.Mute(Some(Muted(false)))).ShouldSucceed();

        this._env.Journal.Entries.ShouldBe([
            ReadModeration,
            GetMember,
            GetRole,
            "begin",
            Insert,
            Replace,
            InsertMute,
            "commit",
            Grant,
            Activate,
            SendDm,
        ]);
        reply.Embed.Author!.Name.ShouldBe("Mute");
        (
            Field(reply.Embed, "Sin Id"),
            Field(reply.Embed, "Moderator"),
            Field(reply.Embed, "Length"),
            Field(reply.Embed, "Reason"),
            Field(reply.Embed, "Notified")
        ).ShouldBe(("**7**", "<@30>", "10 Minutes", "spam", "By DM"));
        FieldNames(reply.Embed).ShouldNotContain("Status");
        var log = reply.Log.ShouldBeSome();
        (log.Guild, log.Type, log.At).ShouldBe((Guild, GuildLogType.Moderation, At));
        var grant = this._env.Discord.RoleChanges.ShouldHaveSingleItem();
        (grant.Kind, grant.Role, grant.Reason).ShouldBe(("grant", MuteRole, Some("spam")));
        var dm = this
            ._env.Discord.DirectMessages.ShouldHaveSingleItem()
            .Message.Embeds.ShouldHaveSingleItem();
        (dm.Author!.Name, dm.Description).ShouldBe(
            ("Muted", "You have been muted in **Test Server** for 10 Minutes by <@30> for spam")
        );
    }

    [Fact]
    public async Task TheSinAndTheMute_AreRecordedAtTheInvocationsTime_WithTheLease()
    {
        (await this.Mute(Some(Muted(false)))).ShouldSucceed();

        (
            Parameter(this._env, "Sins.Insert", "Type"),
            Parameter(this._env, "Sins.Insert", "At")
        ).ShouldBe(((int)SinType.Mute, At));
        (
            Parameter(this._env, MuteSql.InsertPendingName, "Sin"),
            Parameter(this._env, MuteSql.InsertPendingName, "SetAt"),
            Parameter(this._env, MuteSql.InsertPendingName, "EndTime"),
            Parameter(this._env, MuteSql.InsertPendingName, "LeasedUntil"),
            Parameter(this._env, MuteSql.InsertPendingName, "Role")
        ).ShouldBe((SinNumber, At, At.AddMinutes(10), At.AddSeconds(30), MuteRole));
    }

    [Fact]
    public async Task NoReason_LeavesItOut_Everywhere()
    {
        var reply = (await this.Mute(Some(Muted(false)), null)).ShouldSucceed();

        FieldNames(reply.Embed).ShouldNotContain("Reason");
        this._env.Discord.RoleChanges.Single().Reason.IsNone.ShouldBeTrue();
        this._env.Discord.DirectMessages.Single()
            .Message.Embeds.Single()
            .Description.ShouldBe("You have been muted in **Test Server** for 10 Minutes by <@30>");
    }

    /// <summary>Recorded, and applied if they rejoin.</summary>
    [Fact]
    public async Task AnAbsentUser_IsRecorded_NotRanked_NotDmed_AndWaits()
    {
        var reply = (await this.Mute(None)).ShouldSucceed();

        this._env.Journal.Entries.ShouldBe([
            ReadModeration,
            GetMember,
            GetRole,
            "begin",
            Insert,
            Replace,
            InsertMute,
            "commit",
        ]);
        Field(reply.Embed, "Status").ShouldBe("Applies if they rejoin before it ends.");
        Field(reply.Embed, "Notified").ShouldBe("No: they aren't in the server");
        this._env.Telemetry.Counts.ShouldNotContain(count =>
            count.Counter == Counter.MuteTransitions
        );
    }

    [Fact]
    public async Task AMemberAlreadyHoldingTheRole_IsNotGivenItAgain()
    {
        (await this.Mute(Some(Muted()))).ShouldSucceed();

        this._env.Journal.Entries.ShouldNotContain(Grant);
        this._env.Journal.Entries.ShouldContain(Activate);
    }

    [Fact]
    public async Task NoMuteRole_RefusesBeforeAnythingIsRecorded()
    {
        this._env.Settings.Has(Guild, new ModerationConfig());

        (await this.Mute(Some(Muted(false))))
            .ShouldFail()
            .ShouldBeOfType<NotFound>()
            .Message.ShouldBe(MuteMember<CommandRuntime>.NotConfigured);
        this._env.Journal.Entries.ShouldBe([ReadModeration]);
    }

    [Fact]
    public async Task ADeletedMuteRole_RefusesBeforeAnythingIsRecorded()
    {
        this._env.Settings.Has(Guild, new ModerationConfig { MuteRole = new RoleId(999) });

        (await this.Mute(Some(Muted(false))))
            .ShouldFail()
            .ShouldBeOfType<NotFound>()
            .Message.ShouldBe(MuteMember<CommandRuntime>.RoleDeleted);
        this._env.Database.Calls.ShouldBeEmpty();
    }

    /// <summary>Discord would refuse every grant.</summary>
    [Fact]
    public async Task AMuteRoleAboveTheBot_RefusesWithItsRefusal()
    {
        this._env.Discord.Has(TheMuteRole with { Position = 50 });

        var refusal = (await this.Mute(Some(Muted(false))))
            .ShouldFail()
            .ShouldBeOfType<Forbidden>();

        refusal.Refusal.ShouldBeSome().Permission.ShouldBe("Manage Roles");
        this._env.Database.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task ARankRefusal_RecordsNothing()
    {
        (await this.Mute(Some(Member(Target, 30))))
            .ShouldFail()
            .ShouldBeOfType<Forbidden>()
            .Message.ShouldBe("You can't mute someone ranked at or above you.");
        this._env.Journal.Entries.ShouldBe([ReadModeration, GetMember]);
    }

    /// <summary>The mute role doesn't rank the target, so a muted member can be muted again.</summary>
    [Fact]
    public async Task TheMuteRole_DoesntCountTowardsTheTargetsRank() =>
        (await this.Mute(Some(Member(Target, 10, more: (MuteRole, 40))))).ShouldSucceed();

    /// <summary>Nothing is given before the record, so an outage leaves nothing behind.</summary>
    [Fact]
    public async Task ARecordFailure_GivesNoRole()
    {
        this._env.Database.Fails("Sins.Insert", new Unavailable("down"));

        (await this.Mute(Some(Muted(false)))).ShouldFail().ShouldBeOfType<Unavailable>();
        this._env.Journal.Entries.ShouldContain("rollback");
        this._env.Journal.Entries.ShouldNotContain(Grant);
    }

    [Theory]
    [MemberData(nameof(GrantFailures))]
    public async Task AGrantFailure_LeavesItQueued(Error error, string status)
    {
        this._env.Discord.Fails("Discord.GrantRole", error);

        var reply = (await this.Mute(Some(Muted(false)))).ShouldSucceed();

        Field(reply.Embed, "Status").ShouldBe(status);
        this._env.Journal.Entries.ShouldNotContain(Activate);
        this._env.Journal.Entries.ShouldContain(SendDm);
    }

    /// <summary>The role is on, so the reply says so; the processor fixes the row.</summary>
    [Fact]
    public async Task AnActivateFailure_AfterTheGrant_StillSaysApplied()
    {
        this._env.Database.Fails(MuteSql.ActivateName, new Unavailable("down"));

        var reply = (await this.Mute(Some(Muted(false)))).ShouldSucceed();

        FieldNames(reply.Embed).ShouldNotContain("Status");
        this._env.Log.Entries.ShouldContain(entry =>
            entry.Template.Contains("could not mark mute")
        );
        this._env.Telemetry.Counts.ShouldNotContain(count =>
            count.Counter == Counter.MuteTransitions
        );
    }

    [Fact]
    public async Task ABot_IsMuted_WithoutADm()
    {
        var reply = (await this.Mute(Some(Muted(false, true)))).ShouldSucceed();

        this._env.Journal.Entries.ShouldNotContain(SendDm);
        Field(reply.Embed, "Notified").ShouldBe("No: bots can't receive DMs");
    }

    [Fact]
    public async Task TheCounters_SayAppliedByTheCommand()
    {
        (await this.Mute(Some(Muted(false)))).ShouldSucceed();

        this._env.Telemetry.Counts.ShouldContain(count =>
            count.Counter == Counter.MuteTransitions
            && count.Tags.Find(MuteTelemetry.MuteTransition) == Some((object)"activated")
            && count.Tags.Find(MuteTelemetry.MuteVia) == Some((object)"command")
        );
        this._env.Telemetry.Counts.ShouldContain(count =>
            count.Counter == Counter.ModerationActions
        );
    }
}

/// <summary>The /Mute details: root span outcomes, the embed's layout, refusals, and the recorded mute.</summary>
public sealed class MuteMemberDetailTests
{
    private readonly TestEnv _env = Env();

    private Option<object> RootTag =>
        this._env.Telemetry.Spans.Last().Tagged.Find(MuteTelemetry.MuteApplicationTag);

    private Task<Fin<Reply>> Mute(Option<MemberSnapshot> target)
    {
        target.IfSome(member => this._env.Discord.Has(member));
        var request = MuteRequest
            .Validate(Slash("Mute"), new MuteInput(Call(), User(Target), "10m", null))
            .ShouldSucceed();
        return this._env.Run(
            Telemetry<CommandRuntime>.Span(
                Operation.Event("probe", None),
                MuteMember<CommandRuntime>.Run(request)
            )
        );
    }

    [Fact]
    public async Task TheRootSpan_SaysApplied()
    {
        await this.Mute(Some(Muted(false))).ShouldSucceed();
        this.RootTag.ShouldBe(Some((object)"applied"));
    }

    [Fact]
    public async Task TheRootSpan_SaysAwaitingRejoin()
    {
        await this.Mute(None).ShouldSucceed();
        this.RootTag.ShouldBe(Some((object)"awaiting_rejoin"));
    }

    [Fact]
    public async Task TheRootSpan_SaysQueued()
    {
        this._env.Discord.Fails("Discord.GrantRole", FakeDiscord.Outage());
        await this.Mute(Some(Muted(false))).ShouldSucceed();
        this.RootTag.ShouldBe(Some((object)"queued"));
    }

    /// <summary>Length and Notified share the second row, above the Reason.</summary>
    [Fact]
    public async Task LengthAndNotified_ShareARow_AboveTheReason()
    {
        this._env.Discord.Has(Muted(false));
        var request = MuteRequest
            .Validate(Slash("Mute"), new MuteInput(Call(), User(Target), "10m", "spam"))
            .ShouldSucceed();

        var reply = await this._env.Run(MuteMember<CommandRuntime>.Run(request)).ShouldSucceed();

        reply
            .Embed.Fields!.Select(field => (field.Name, field.Inline))
            .ShouldBe([
                ("User", true),
                ("Sin Id", true),
                ("Moderator", true),
                ("Length", true),
                ("Notified", true),
                ("Reason", false),
            ]);
    }

    [Fact]
    public async Task ARoleAboveTheBot_IsExplained_WithItsRefusal()
    {
        this._env.Discord.Has(TheMuteRole with { Position = 50 });

        var refused = (await this.Mute(Some(Muted(false))))
            .ShouldFail()
            .ShouldBeOfType<Forbidden>();

        refused.Message.ShouldBe(
            "I can't give the mute role: it's at or above my highest role. I need **Manage Roles**, "
                + "and my role above the mute role."
        );
        refused.Refusal.ShouldBe(
            new BotRefusal(Guild, None, "Manage Roles", "give the mute role", true)
        );
    }

    /// <summary>The grant's own NotFound wording, for a role deleted between the checks and the grant.</summary>
    [Fact]
    public async Task ARoleGoneByTheProcessorsTry_IsQueuedAsRoleGone()
    {
        this._env.Settings.Has(Guild, new ModerationConfig { MuteRole = new RoleId(999) });
        var mute = AMute(new ItemState.Pending(), At.AddHours(1), new RoleId(998));
        this._env.Discord.Has(Muted(false));

        var application = (
            await this._env.Run(
                MuteActions<GrimoireRuntime>.Apply(mute, Some(new RoleId(999)), "x")
            )
        )
            .ShouldSucceed()
            .ShouldBeOfType<MuteApplication.Queued>();

        (application.Error.Message, application.Failure).ShouldBe(
            ("The mute role no longer exists.", Some(ItemFailure.RoleGone))
        );
    }

    /// <summary>An Active mute's role given again stays Active: nothing to activate.</summary>
    [Fact]
    public async Task GivingAnActiveMuteAgain_DoesntActivateIt()
    {
        var mute = AMute(new ItemState.Active(At), At.AddHours(1));
        this._env.Discord.Has(Muted(false));

        var applied = (
            await this._env.Run(
                MuteActions<GrimoireRuntime>.Give(mute, Muted(false), MuteRole, "x")
            )
        )
            .ShouldSucceed()
            .ShouldBeOfType<MuteApplication.Applied>();

        applied.Activated.ShouldBeTrue();
        this._env.Journal.Entries.ShouldNotContain("db Mutes.Activate");
    }

    /// <summary>The recorded mute carries its lease, as the row does.</summary>
    [Fact]
    public async Task TheRecordedMute_CarriesItsLease()
    {
        var mute = await this
            ._env.Run(
                MuteActions<GrimoireRuntime>.Record(
                    NewSin.Mute(
                        new ModerationActor.Moderator(new ModeratorId(Moderator.Value)),
                        Target,
                        Guild,
                        At,
                        None
                    ),
                    new MuteOrder(
                        Guild,
                        Target,
                        new ModerationActor.Moderator(new ModeratorId(Moderator.Value)),
                        At,
                        ModerationDuration.From(DurationType.Minutes, 10).ShouldSucceed(),
                        MuteRole
                    ),
                    new ModeratorId(Moderator.Value)
                )
            )
            .ShouldSucceed();

        (mute.State, mute.Retry).ShouldBe(
            (new ItemState.Pending().As(), new OutboxRetry(0, Some(At.AddSeconds(30)), None))
        );
    }
}
