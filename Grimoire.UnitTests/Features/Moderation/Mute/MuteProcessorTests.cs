// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Mute;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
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

#pragma warning disable IDE0065
using Mute = Grimoire.Domain.Mute;
#pragma warning restore IDE0065

/// <summary>What the processor does with each due mute.</summary>
public sealed class MuteProcessorTests
{
    private const string Activate = "db Mutes.Activate";
    private const string Expire = "db Mutes.Expire";
    private const string Failed = "db Mutes.Failed";
    private const string Park = "db Mutes.Park";

    private static readonly DateTimeOffset _now = At.AddMinutes(1);
    private readonly TestEnv _env = Env();

    private string Logged =>
        this._env.GuildLog.Sent.ShouldHaveSingleItem().Message.Embeds.Single().Description!;

    private object? Next => Parameter(this._env, MuteSql.FailedName, "Next");

    private static Mute Pending(int attempts = 0) =>
        AMute(new ItemState.Pending(), At.AddDays(1), attempts: attempts);

    private static Mute Ended(int attempts = 0) =>
        AMute(new ItemState.Active(At), At, attempts: attempts);

    /// <summary>Inside an item span, as the worker runs it, so span events have somewhere to go.</summary>
    private Task<Fin<Unit>> Process(Mute mute, Option<MemberSnapshot> member)
    {
        member.IfSome(present => this._env.Discord.Has(present));
        return this._env.Run(
            Telemetry<GrimoireRuntime>.Span(
                Operation.WorkerItem(nameof(MuteProcessor), "mute 7"),
                MuteProcessing<GrimoireRuntime>.Process(mute, _now)
            )
        );
    }

    [Fact]
    public async Task APendingMute_IsGiven_Activated_AndLogged()
    {
        await this.Process(Pending(), Some(Muted(false))).ShouldSucceed();

        this._env.Journal.Entries.ShouldContain(Grant);
        this._env.Journal.Entries.ShouldContain(Activate);
        this._env.Discord.RoleChanges.Single().Reason.ShouldBe(Some("Mute applied"));
        this.Logged.ShouldBe("Mute on <@40> is now in force.");
        this._env.Telemetry.Counts.ShouldContain(count =>
            count.Counter == Counter.MuteTransitions
            && count.Tags.Find(MuteTelemetry.MuteVia) == Some((object)"processor")
        );
    }

    /// <summary>An absent member's mute waits an hour, and no try is used.</summary>
    [Fact]
    public async Task AnAbsentMembersMute_IsParked()
    {
        await this.Process(Pending(), None).ShouldSucceed();

        Parameter(this._env, MuteSql.ParkName, "Next").ShouldBe(_now.AddHours(1));
        this._env.Journal.Entries.ShouldNotContain(Failed);
    }

    [Fact]
    public async Task ARefusedGrant_UsesATry_AndTellsTheGuild()
    {
        this._env.Discord.Fails(
            "Discord.GrantRole",
            FakeDiscord.MissingPermission(Guild, "Manage Roles")
        );

        await this.Process(Pending(), Some(Muted(false))).ShouldSucceed();

        (this.Next, Parameter(this._env, MuteSql.FailedName, "Failure")).ShouldBe(
            ((object?)_now.AddMinutes(1), (object?)"Refused")
        );
        this._env.GuildIssues.Reported.ShouldHaveSingleItem().Code.ShouldBe("mute.cannot-mute:40");
    }

    [Fact]
    public async Task AfterThreeTries_AnApplyIsRetriedHourly()
    {
        this._env.Discord.Fails(
            "Discord.GrantRole",
            FakeDiscord.MissingPermission(Guild, "Manage Roles")
        );

        await this.Process(Pending(3), Some(Muted(false))).ShouldSucceed();

        this.Next.ShouldBe(_now.AddHours(1));
    }

    /// <summary>An outage uses up no try; the item fails, which fails the tick and alerts.</summary>
    [Fact]
    public async Task AnOutage_FailsTheItem_WithoutUsingATry()
    {
        this._env.Discord.Fails("Discord.GrantRole", FakeDiscord.Outage());

        (await this.Process(Pending(), Some(Muted(false))))
            .ShouldFail()
            .ShouldBeOfType<Unavailable>();
        this._env.Journal.Entries.ShouldNotContain(Failed);
    }

    [Fact]
    public async Task ADefect_IsStored_ThenFailsTheItem()
    {
        this._env.Discord.Fails(
            "Discord.GrantRole",
            Error.New(new InvalidOperationException("bug"))
        );

        (await this.Process(Pending(), Some(Muted(false)))).ShouldFail();
        Parameter(this._env, MuteSql.FailedName, "Failure").ShouldBe("Defect");
    }

    [Fact]
    public async Task NoRoleLeft_IsStored_AndTheGuildIsTold()
    {
        this._env.Settings.Has(Guild, new ModerationConfig { MuteRole = new RoleId(999) });

        await this.Process(
                AMute(new ItemState.Pending(), At.AddHours(1), new RoleId(998)),
                Some(Muted(false))
            )
            .ShouldSucceed();

        Parameter(this._env, MuteSql.FailedName, "Failure").ShouldBe("RoleGone");
        this._env.GuildIssues.Reported.ShouldHaveSingleItem().Code.ShouldBe("mute.role-missing");
    }

    [Fact]
    public async Task AnEndedMute_LosesItsRole_Expires_Dms_AndLogs()
    {
        await this.Process(Ended(), Some(Muted())).ShouldSucceed();

        this._env.Discord.RoleChanges.Single()
            .ShouldBe(new FakeRoleChange("revoke", Guild, Target, MuteRole, Some("Mute expired")));
        Parameter(this._env, MuteSql.ExpireName, "GaveUp").ShouldBeNull();
        this._env.Discord.DirectMessages.Single()
            .Message.Embeds.Single()
            .Description.ShouldBe("Your mute in **Test Server** has ended.");
        this.Logged.ShouldBe("Mute on <@40> has expired.");
        this._env.Telemetry.Counts.ShouldContain(count =>
            count.Counter == Counter.MuteTransitions
            && count.Tags.Find(MuteTelemetry.MuteTransition) == Some((object)"expired")
        );
    }

    [Fact]
    public async Task ARoleTakenOffByHand_IsNotRevokedAgain()
    {
        await this.Process(Ended(), Some(Muted(false))).ShouldSucceed();

        this._env.Journal.Entries.ShouldNotContain(Revoke);
        this._env.Journal.Entries.ShouldContain(Expire);
        this._env.Discord.DirectMessages.ShouldHaveSingleItem();
    }

    /// <summary>Absent at the end, the mute is over; nothing to take off.</summary>
    [Fact]
    public async Task AnAbsentMember_IsExpiredAtOnce_WithTargetGone()
    {
        await this.Process(Ended(), None).ShouldSucceed();

        Parameter(this._env, MuteSql.ExpireName, "GaveUp").ShouldBe("TargetGone");
        this._env.Discord.DirectMessages.ShouldBeEmpty();
        this._env.GuildLog.Sent.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task ADeletedRole_IsExpiredAtOnce_AndReportedOnlyWhenOneIsConfigured(
        bool configured,
        int issues
    )
    {
        this._env.Settings.Has(
            Guild,
            configured
                ? new ModerationConfig { MuteRole = new RoleId(999) }
                : new ModerationConfig()
        );

        await this.Process(AMute(new ItemState.Active(At), At, new RoleId(998)), Some(Muted()))
            .ShouldSucceed();

        Parameter(this._env, MuteSql.ExpireName, "GaveUp").ShouldBe("RoleGone");
        this._env.GuildIssues.Reported.Count.ShouldBe(issues);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 4)]
    [InlineData(2, 10)]
    public async Task ARefusedRevoke_IsRetried_At1_5And15Minutes(int attempts, int minutes)
    {
        this._env.Discord.Fails(
            "Discord.RevokeRole",
            FakeDiscord.MissingPermission(Guild, "Manage Roles")
        );

        await this.Process(Ended(attempts), Some(Muted())).ShouldSucceed();

        this.Next.ShouldBe(_now.AddMinutes(minutes));
        this._env.Journal.Entries.ShouldNotContain(Expire);
        this._env.GuildIssues.Reported.ShouldHaveSingleItem()
            .Code.ShouldBe("mute.cannot-unmute:40");
        this._env.Telemetry.Spans.ShouldContain(span =>
            span.Events.Exists(e => e.Name == ModerationTelemetry.OutboxFailedEvent)
        );
    }

    /// <summary>After about 15 minutes, close it and say the role may still be on.</summary>
    [Fact]
    public async Task AFourthRefusal_GivesUp()
    {
        this._env.Discord.Fails(
            "Discord.RevokeRole",
            FakeDiscord.MissingPermission(Guild, "Manage Roles")
        );

        await this.Process(Ended(3), Some(Muted())).ShouldSucceed();

        Parameter(this._env, MuteSql.ExpireName, "GaveUp").ShouldBe("Refused");
        this._env.Journal.Entries.ShouldNotContain(Failed);
        var log = this._env.GuildLog.Sent.ShouldHaveSingleItem().Message.Embeds.Single();
        log.Description.ShouldBe(
            "Mute on <@40> ended, but I couldn't take the mute role off: I'm not allowed to "
                + "(Manage Roles, or the role order). Remove it by hand."
        );
        log.Color!.Value.ShouldBe(GrimoireColor.Red);
        this._env.Telemetry.Counts.ShouldContain(count =>
            count.Counter == Counter.MuteTransitions
            && count.Tags.Find(MuteTelemetry.MuteTransition) == Some((object)"gave_up")
        );
        this._env.Telemetry.Counts.ShouldNotContain(count =>
            count.Counter == Counter.MuteTransitions
            && count.Tags.Find(MuteTelemetry.MuteTransition) == Some((object)"expired")
        );
    }

    [Fact]
    public async Task AnOutage_OnTheRevoke_UsesNoTry()
    {
        this._env.Discord.Fails("Discord.RevokeRole", FakeDiscord.Outage());

        (await this.Process(Ended(), Some(Muted()))).ShouldFail().ShouldBeOfType<Unavailable>();
        this._env.Journal.Entries.ShouldNotContain(Failed);
        this._env.Journal.Entries.ShouldNotContain(Expire);
    }

    [Fact]
    public async Task ABot_IsNotDmed()
    {
        await this.Process(Ended(), Some(Muted(bot: true))).ShouldSucceed();

        this._env.Discord.DirectMessages.ShouldBeEmpty();
        this.Logged.ShouldBe("Mute on <@40> has expired.");
    }

    /// <summary>A mute that never reached its member ends quietly, with its own line.</summary>
    [Fact]
    public async Task APendingMuteAtItsEnd_EndsWithoutADm()
    {
        await this.Process(AMute(new ItemState.Pending(), At), Some(Muted(false))).ShouldSucceed();

        this._env.Journal.Entries.ShouldContain(Expire);
        this._env.Journal.Entries.ShouldNotContain(Grant);
        this._env.Discord.DirectMessages.ShouldBeEmpty();
        this.Logged.ShouldBe("Mute on <@40> ended before it could be applied.");
    }

    [Fact]
    public async Task APendingMuteOfAnAbsentMember_EndsWithItsLine()
    {
        await this.Process(AMute(new ItemState.Pending(), At), None).ShouldSucceed();

        this.Logged.ShouldBe("Mute on <@40> ended before it could be applied.");
    }

    /// <summary>A newer mute replaced this one while the role came off, so the newer one is given again.</summary>
    [Fact]
    public async Task ALostRace_WithANewerMute_ReappliesIt()
    {
        this._env.Database.Affects(MuteSql.ExpireName, 0)
            .Returns(
                MuteSql.InForceName,
                Row(AMute(new ItemState.Active(_now), At.AddDays(1), sin: new SinId(8)))
            );

        await this.Process(Ended(), Some(Muted())).ShouldSucceed();

        this._env.Discord.RoleChanges.Select(change => change.Kind).ShouldBe(["revoke", "grant"]);
        this._env.Discord.DirectMessages.ShouldBeEmpty();
        this._env.GuildLog.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task ALostRace_WithAnUnmute_DoesNothingMore()
    {
        this._env.Database.Affects(MuteSql.ExpireName, 0);

        await this.Process(Ended(), Some(Muted())).ShouldSucceed();

        this._env.Discord.RoleChanges.ShouldHaveSingleItem().Kind.ShouldBe("revoke");
        this._env.GuildLog.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnActiveMuteBeforeItsEnd_IsLeftAlone()
    {
        await this.Process(AMute(new ItemState.Active(At), At.AddDays(1)), Some(Muted()))
            .ShouldSucceed();

        this._env.Journal.Entries.ShouldBeEmpty();
    }
}

/// <summary>The processor's edge branches: races, defects, give-ups, and its logs and DMs.</summary>
public sealed class MuteProcessorEdgeTests
{
    private static readonly DateTimeOffset _now = At.AddMinutes(1);
    private readonly TestEnv _env = Env();

    private static Mute Ended(int attempts = 0) =>
        AMute(new ItemState.Active(At), At, attempts: attempts);

    private Task<Fin<Unit>> Process(Mute mute, Option<MemberSnapshot> member)
    {
        member.IfSome(present => this._env.Discord.Has(present));
        return this._env.Run(
            Telemetry<GrimoireRuntime>.Span(
                Operation.WorkerItem(nameof(MuteProcessor), "mute 7"),
                MuteProcessing<GrimoireRuntime>.Process(mute, _now)
            )
        );
    }

    private bool Counted(string transition) =>
        this._env.Telemetry.Counts.Exists(count =>
            count.Counter == Counter.MuteTransitions
            && count.Tags.Find(MuteTelemetry.MuteTransition) == Some((object)transition)
        );

    /// <summary>The member left between the lookup and the grant: parked like any absent member, no try used.</summary>
    [Fact]
    public async Task AGrantThatFindsNoMember_IsParked()
    {
        this._env.Discord.Fails("Discord.GrantRole", new NotFound("That member no longer exists."));

        await this.Process(AMute(new ItemState.Pending(), At.AddDays(1)), Some(Muted(false)))
            .ShouldSucceed();

        Parameter(this._env, MuteSql.ParkName, "Next").ShouldBe(_now.AddHours(1));
        this._env.Journal.Entries.ShouldNotContain("db Mutes.Failed");
    }

    [Fact]
    public async Task ADefectOnTheRevoke_IsStored_NotReportedToTheGuild_AndFailsTheItem()
    {
        this._env.Discord.Fails(
            "Discord.RevokeRole",
            Error.New(new InvalidOperationException("bug"))
        );

        (await this.Process(Ended(), Some(Muted()))).ShouldFail();

        Parameter(this._env, MuteSql.FailedName, "Failure").ShouldBe("Defect");
        this._env.GuildIssues.Reported.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(0, "1")]
    [InlineData(2, "3")]
    public async Task TheFailedEvent_NamesTheFailureAndTheTry(int attempts, string attempt)
    {
        this._env.Discord.Fails(
            "Discord.RevokeRole",
            FakeDiscord.MissingPermission(Guild, "Manage Roles")
        );

        await this.Process(Ended(attempts), Some(Muted())).ShouldSucceed();

        var failed = this
            ._env.Telemetry.Spans.SelectMany(span => span.Events)
            .Single(e => e.Name == ModerationTelemetry.OutboxFailedEvent)
            .Tags;
        (
            failed.Find(ModerationTelemetry.OutboxFailure),
            failed.Find(TelemetryNames.Attempt)
        ).ShouldBe((Some((object)"Refused"), Some((object)attempt)));
    }

    /// <summary>A race: an unmute ended it while nothing was left to lift. Nothing more is said.</summary>
    [Fact]
    public async Task NothingToLift_ButAlreadyEnded_SaysNothing()
    {
        this._env.Database.Affects(MuteSql.ExpireName, 0);
        this._env.Settings.Has(Guild, new ModerationConfig { MuteRole = new RoleId(999) });

        await this.Process(AMute(new ItemState.Pending(), At, new RoleId(998)), Some(Muted(false)))
            .ShouldSucceed();

        this._env.GuildIssues.Reported.ShouldBeEmpty();
        this._env.GuildLog.Sent.ShouldBeEmpty();
        this.Counted("expired").ShouldBeFalse();
    }

    [Fact]
    public async Task AGiveUp_ThatLostARace_SaysNothing()
    {
        this._env.Discord.Fails(
            "Discord.RevokeRole",
            FakeDiscord.MissingPermission(Guild, "Manage Roles")
        );
        this._env.Database.Affects(MuteSql.ExpireName, 0);

        await this.Process(Ended(3), Some(Muted())).ShouldSucceed();

        this._env.GuildLog.Sent.ShouldBeEmpty();
        this.Counted("gave_up").ShouldBeFalse();
    }

    /// <summary>A defect also gives up after the last try, says so, and still fails the item for its alert.</summary>
    [Fact]
    public async Task ADefect_GivesUpAfterTheLastTry_Too()
    {
        this._env.Discord.Fails(
            "Discord.RevokeRole",
            Error.New(new InvalidOperationException("bug"))
        );

        (await this.Process(Ended(3), Some(Muted()))).ShouldFail();

        Parameter(this._env, MuteSql.ExpireName, "GaveUp").ShouldBe("Defect");
        this._env.GuildLog.Sent.Single()
            .Message.Embeds.Single()
            .Description.ShouldBe(
                "Mute on <@40> ended, but I couldn't take the mute role off: something went wrong. Remove it by hand."
            );
    }

    [Fact]
    public async Task TheGiveUpLog_HasItsTitle()
    {
        this._env.Discord.Fails(
            "Discord.RevokeRole",
            FakeDiscord.MissingPermission(Guild, "Manage Roles")
        );

        await this.Process(Ended(3), Some(Muted())).ShouldSucceed();

        this._env.GuildLog.Sent.Single()
            .Message.Embeds.Single()
            .Author!.Name.ShouldBe("Mute ended");
    }

    [Fact]
    public async Task TheExpiryDm_HasItsTitle_AndNamesTheServerEvenWhenItCantBeLookedUp()
    {
        this._env.Discord.Fails("Discord.GetGuild", FakeDiscord.Outage(), 4);

        await this.Process(Ended(), Some(Muted())).ShouldSucceed();

        var dm = this._env.Discord.DirectMessages.Single().Message.Embeds.Single();
        (dm.Author!.Name, dm.Description).ShouldBe(
            ("Mute ended", "Your mute in **the server** has ended.")
        );
    }

    [Fact]
    public async Task ANewerMute_IsReappliedWithItsReason()
    {
        this._env.Database.Affects(MuteSql.ExpireName, 0)
            .Returns(
                MuteSql.InForceName,
                Row(AMute(new ItemState.Active(_now), At.AddDays(1), sin: new SinId(8)))
            );

        await this.Process(Ended(), Some(Muted())).ShouldSucceed();

        this._env.Discord.RoleChanges.Last().Reason.ShouldBe(Some("Mute applied"));
    }

    [Fact]
    public async Task TheSameMuteInForce_IsNotReapplied()
    {
        this._env.Database.Affects(MuteSql.ExpireName, 0)
            .Returns(MuteSql.InForceName, Row(Ended()));

        await this.Process(Ended(), Some(Muted())).ShouldSucceed();

        this._env.Discord.RoleChanges.ShouldHaveSingleItem().Kind.ShouldBe("revoke");
    }
}

/// <summary>The worker's own tick: the guild filter, the items and the backlog.</summary>
public sealed class MuteProcessorTickTests
{
    private readonly OutboxBacklog _backlog = new();
    private readonly TestEnv _env = Env();

    private Task Tick() =>
        new MuteProcessor(this._env.Env, this._backlog).RunTickAsync(CancellationToken.None);

    [Fact]
    public async Task BeforeTheGuildDownload_NothingIsRead()
    {
        this._env.Discord.Guilds = Seq<GuildId>();

        await this.Tick();

        this._env.Database.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task ATick_ReadsTheBotsGuilds_RunsEachMute_AndRecordsTheBacklog()
    {
        this._env.Discord.Guilds = Seq(Guild);
        this._env.Discord.Has(Muted());
        this._env.Clock.Advance(At.AddMinutes(1) - this._env.Clock.Now);
        this._env.Database.Returns(
            MuteSql.DueName,
            Row(AMute(new ItemState.Active(At), At)),
            Row(
                AMute(new ItemState.Pending(), At.AddDays(1), sin: new SinId(8)) with
                {
                    User = new UserId(41),
                }
            )
        );

        await this.Tick();

        Parameter(this._env, MuteSql.DueName, "Guilds").ShouldBe(new[] { (long)Guild.Value });
        Parameter(this._env, MuteSql.DueName, "Limit").ShouldBe(MuteProcessor.Limit);
        this._env.Journal.Entries.ShouldContain("db Mutes.Expire");
        this._env.Journal.Entries.ShouldContain("db Mutes.Park");
        this._backlog.Due.OrderBy(due => due.Phase)
            .ShouldBe([("mute", "apply", 1), ("mute", "lift", 1)]);
        this._env.Telemetry.Spans.Count(span => span.Operation.Kind == OperationKind.WorkerItem)
            .ShouldBe(2);
        this._env.Telemetry.Spans.ShouldContain(span =>
            span.Operation.Tags.Find(TelemetryNames.WorkerItem) == Some((object)"mute 7")
        );
    }
}
