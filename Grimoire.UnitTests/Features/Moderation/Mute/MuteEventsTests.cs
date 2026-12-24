// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Mute;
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

#pragma warning disable IDE0065
using Mute = Grimoire.Domain.Mute;
#pragma warning restore IDE0065

/// <summary>A member joins: leaving and rejoining doesn't escape a mute.</summary>
public sealed class MuteRejoinedTests
{
    private const string InForce = "db Mutes.InForce";
    private const string Activate = "db Mutes.Activate";

    private readonly TestEnv _env = Env();

    public MuteRejoinedTests()
    {
        this._env.Clock.Advance(At - this._env.Clock.Now + TimeSpan.FromMinutes(1));
    }

    private Task<Fin<Unit>> Join(Option<Mute> mute, MemberSnapshot? member = null)
    {
        this._env.Discord.Has(member ?? Muted(false));
        mute.IfSome(found => this._env.Database.Returns(MuteSql.InForceName, Row(found)));
        return this._env.Run(MuteRejoined<GrimoireRuntime>.Handle(Guild, Target));
    }

    /// <summary>The role is back; the mute stays as it was.</summary>
    [Fact]
    public async Task AnActiveMute_GivesTheRoleBack()
    {
        await this.Join(AMute(new ItemState.Active(At), At.AddHours(1))).ShouldSucceed();

        this._env.Discord.RoleChanges.Single()
            .ShouldBe(
                new FakeRoleChange("grant", Guild, Target, MuteRole, Some("Rejoined while muted"))
            );
        this._env.Journal.Entries.ShouldNotContain(Activate);
        this._env.GuildLog.Sent.Single()
            .Message.Embeds.Single()
            .Description.ShouldBe("<@40> rejoined while muted; the mute role is back on.");
        this._env.Telemetry.Counts.ShouldContain(count =>
            count.Counter == Counter.MutesRestored
            && count.Tags.Find(MuteTelemetry.MuteVia) == Some((object)"rejoin")
        );
    }

    /// <summary>A mute waiting for them applies now.</summary>
    [Fact]
    public async Task APendingMute_IsAppliedAndActivated()
    {
        await this.Join(AMute(new ItemState.Pending(), At.AddHours(1))).ShouldSucceed();

        this._env.Journal.Entries.ShouldContain(Grant);
        this._env.Journal.Entries.ShouldContain(Activate);
        this._env.GuildLog.Sent.Single()
            .Message.Embeds.Single()
            .Description.ShouldBe("Mute on <@40> is now in force.");
    }

    /// <summary>Past its end, it's the processor's to close.</summary>
    [Fact]
    public async Task AMutePastItsEnd_GivesNothing()
    {
        await this.Join(AMute(new ItemState.Active(At), At)).ShouldSucceed();

        this._env.Discord.RoleChanges.ShouldBeEmpty();
    }

    [Fact]
    public async Task AMuteEndingRightNow_GivesNothing()
    {
        await this.Join(AMute(new ItemState.Active(At), At.AddMinutes(1))).ShouldSucceed();

        this._env.Discord.RoleChanges.ShouldBeEmpty();
    }

    [Fact]
    public async Task NoMute_GivesNothing()
    {
        await this.Join(None).ShouldSucceed();

        this._env.Discord.RoleChanges.ShouldBeEmpty();
    }

    /// <summary>The gate comes before the query.</summary>
    [Fact]
    public async Task ModerationOff_DoesntEvenLook()
    {
        this._env.Settings.Has(Guild, new ModuleStates { Moderation = false });

        await this.Join(AMute(new ItemState.Active(At), At.AddHours(1))).ShouldSucceed();

        this._env.Journal.Entries.ShouldNotContain(InForce);
    }

    [Fact]
    public async Task ADeletedRecordedRole_GivesTheConfiguredOne()
    {
        await this.Join(AMute(new ItemState.Active(At), At.AddHours(1), new RoleId(401)))
            .ShouldSucceed();

        this._env.Discord.RoleChanges.Single().Role.ShouldBe(MuteRole);
    }

    [Fact]
    public async Task ARefusedGrant_OnAPendingMute_UsesATry()
    {
        this._env.Discord.Fails(
            "Discord.GrantRole",
            FakeDiscord.MissingPermission(Guild, "Manage Roles")
        );

        await this.Join(AMute(new ItemState.Pending(), At.AddHours(1))).ShouldSucceed();

        Parameter(this._env, MuteSql.FailedName, "Failure").ShouldBe("Refused");
    }

    [Fact]
    public async Task ARefusedGrant_OnAnActiveMute_TellsTheGuild()
    {
        this._env.Discord.Fails(
            "Discord.GrantRole",
            FakeDiscord.MissingPermission(Guild, "Manage Roles")
        );

        await this.Join(AMute(new ItemState.Active(At), At.AddHours(1))).ShouldSucceed();

        this._env.GuildIssues.Reported.Single().Code.ShouldBe("mute.cannot-mute:40");
        this._env.Journal.Entries.ShouldNotContain("db Mutes.Failed");
    }

    [Fact]
    public async Task AnOutage_FailsTheHandler()
    {
        this._env.Discord.Fails("Discord.GrantRole", FakeDiscord.Outage());

        (await this.Join(AMute(new ItemState.Active(At), At.AddHours(1))))
            .ShouldFail()
            .ShouldBeOfType<Unavailable>();
    }
}

/// <summary>The startup check.</summary>
public sealed class MuteRestoreTests
{
    private static readonly UserId _other = new(41);
    private readonly TestEnv _env = Env();

    private Task<Fin<Unit>> Restore(params Mute[] mutes)
    {
        this._env.Database.Returns(MuteSql.ActiveInGuildsName, mutes.Select(Row).ToArray());
        return this._env.Run(
            Telemetry<GrimoireRuntime>.Span(
                Operation.Event(MuteRestore<GrimoireRuntime>.Handler, None),
                MuteRestore<GrimoireRuntime>.Handle([Guild])
            )
        );
    }

    private (Option<object> Checked, Option<object> Restored) Counts()
    {
        var root = this._env.Telemetry.Single(
            Operation.Event(MuteRestore<GrimoireRuntime>.Handler, None).SpanName
        );
        return (
            root.Tagged.Find(MuteTelemetry.MutesChecked),
            root.Tagged.Find(MuteTelemetry.MutesRestoredCount)
        );
    }

    /// <summary>Every skip and failure counts as checked, not restored.</summary>
    [Theory]
    [InlineData("holds it")]
    [InlineData("absent")]
    [InlineData("moderation off")]
    [InlineData("no role")]
    [InlineData("refused")]
    public async Task ASkipOrFailure_IsCheckedButNotRestored(string situation)
    {
        if (situation != "absent")
            this._env.Discord.Has(Muted(situation == "holds it"));
        if (situation == "moderation off")
            this._env.Settings.Has(Guild, new ModuleStates { Moderation = false });
        if (situation == "no role")
            this._env.Settings.Has(Guild, new ModerationConfig());
        if (situation == "refused")
            this._env.Discord.Fails(
                "Discord.GrantRole",
                FakeDiscord.MissingPermission(Guild, "Manage Roles")
            );

        await this.Restore(
                situation == "no role"
                    ? AMute(new ItemState.Active(At), At.AddHours(1), new RoleId(998))
                    : Active()
            )
            .ShouldSucceed();

        this.Counts().ShouldBe((Some((object)1), Some((object)0)));
        this._env.Log.Entries.ShouldContain(entry =>
            entry.Template == "The startup check looked at {Checked} mutes and restored {Restored}"
        );
    }

    private static Mute Active(UserId? user = null) =>
        AMute(new ItemState.Active(At), At.AddHours(1)) with
        {
            User = user ?? Target,
        };

    [Fact]
    public async Task AMemberWithoutTheRole_GetsItBack_AndItsLogged()
    {
        this._env.Discord.Has(Muted(false));

        await this.Restore(Active()).ShouldSucceed();

        this._env.Discord.RoleChanges.Single()
            .ShouldBe(
                new FakeRoleChange(
                    "grant",
                    Guild,
                    Target,
                    MuteRole,
                    Some(MuteRestore<GrimoireRuntime>.AuditReason)
                )
            );
        this._env.GuildLog.Sent.Single()
            .Message.Embeds.Single()
            .Description.ShouldBe("<@40> rejoined while I was offline; the mute role is back on.");
        this._env.Telemetry.Counts.ShouldContain(count =>
            count.Counter == Counter.MutesRestored
            && count.Tags.Find(MuteTelemetry.MuteVia) == Some((object)"startup")
        );
        var root = this._env.Telemetry.Single(
            Operation.Event(MuteRestore<GrimoireRuntime>.Handler, None).SpanName
        );
        (
            root.Tagged.Find(MuteTelemetry.MutesChecked),
            root.Tagged.Find(MuteTelemetry.MutesRestoredCount)
        ).ShouldBe((Some((object)1), Some((object)1)));
    }

    /// <summary>No state changes: the restored role is the mute already in force.</summary>
    [Fact]
    public async Task NothingIsWritten()
    {
        this._env.Discord.Has(Muted(false));

        await this.Restore(Active()).ShouldSucceed();

        this._env.Database.Calls.ShouldHaveSingleItem().Name.ShouldBe(MuteSql.ActiveInGuildsName);
    }

    [Fact]
    public async Task AMemberHoldingTheRole_IsLeftAlone()
    {
        this._env.Discord.Has(Muted());

        await this.Restore(Active()).ShouldSucceed();

        this._env.Discord.RoleChanges.ShouldBeEmpty();
    }

    /// <summary>The rejoin handler gives it back when they return.</summary>
    [Fact]
    public async Task AnAbsentMember_IsLeftForTheRejoin()
    {
        await this.Restore(Active()).ShouldSucceed();

        this._env.Discord.RoleChanges.ShouldBeEmpty();
    }

    [Fact]
    public async Task ModerationOff_IsSkipped()
    {
        this._env.Settings.Has(Guild, new ModuleStates { Moderation = false });
        this._env.Discord.Has(Muted(false));

        await this.Restore(Active()).ShouldSucceed();

        this._env.Discord.RoleChanges.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task NoRoleLeft_IsSkipped_AndReportedWhenOneIsConfigured(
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
        this._env.Discord.Has(Muted(false));

        await this.Restore(AMute(new ItemState.Active(At), At.AddHours(1), new RoleId(998)))
            .ShouldSucceed();

        this._env.Discord.RoleChanges.ShouldBeEmpty();
        this._env.GuildIssues.Reported.Count.ShouldBe(issues);
    }

    /// <summary>Each mute on its own: a refusal on one doesn't stop the next.</summary>
    [Fact]
    public async Task AFailureOnOne_StillChecksTheRest()
    {
        this._env.Discord.Has(Muted(false));
        this._env.Discord.Has(Member(_other, 10));
        this._env.Discord.Fails(
            "Discord.GrantRole",
            FakeDiscord.MissingPermission(Guild, "Manage Roles"),
            1
        );

        await this.Restore(Active(), Active(_other)).ShouldSucceed();

        this._env.Discord.RoleChanges.ShouldHaveSingleItem().User.ShouldBe(_other);
        this._env.Log.Entries.ShouldContain(entry =>
            entry.Template.StartsWith("Could not restore mute")
        );
        this._env.GuildIssues.Reported.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task AnOutageOnOne_StillChecksTheRest()
    {
        this._env.Discord.Has(Muted(false));
        this._env.Discord.Has(Member(_other, 10));
        this._env.Discord.Fails("Discord.GrantRole", FakeDiscord.Outage(), 4);

        await this.Restore(Active(), Active(_other)).ShouldSucceed();

        this._env.Discord.RoleChanges.ShouldHaveSingleItem().User.ShouldBe(_other);
    }

    [Fact]
    public async Task TheQuerysFailure_FailsTheHandler()
    {
        this._env.Database.Fails(MuteSql.ActiveInGuildsName, new Unavailable("down"));

        (await this.Restore()).ShouldFail().ShouldBeOfType<Unavailable>();
    }
}
