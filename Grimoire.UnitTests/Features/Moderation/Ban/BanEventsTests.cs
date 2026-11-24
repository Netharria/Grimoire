// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.
using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Ban;
using Grimoire.Features.Moderation.Sins;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Settings.Enums;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using Microsoft.Extensions.Logging;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;
using static Grimoire.UnitTests.Features.Moderation.ModerationFixture;

namespace Grimoire.UnitTests.Features.Moderation.Ban;

/// <summary>The ban event: the only writer of ban sins (KI-03, spec 3.3 section 2.1).</summary>
public sealed class BanAddedTests
{
    private const string Insert = "db Sins.Insert";
    private const string Audit = "discord Discord.FindAuditLogEntry";
    private const string GetBan = "discord Discord.GetBan";

    private readonly TestEnv _env = new();

    public BanAddedTests()
    {
        this._env.Settings.Has(Guild, new ModuleStates { Moderation = true });
        this._env.Database.Returns("Sins.Insert", SinNumber);
    }

    private Task<Fin<LanguageExt.Unit>> Handle() => this._env.Run(BanAdded<GrimoireRuntime>.Handle(Guild, Target));

    private object Parameters => this._env.Database.Calls.ShouldHaveSingleItem().Parameters!;

    private DSharpPlus.Entities.DiscordEmbed Logged =>
        this._env.GuildLog.Sent.ShouldHaveSingleItem().Message.Embeds.ShouldHaveSingleItem();

    private async Task<PendingBan> Claimed(string? reason = "spam")
    {
        var claim = new BanClaim(new ModeratorId(Moderator.Value),
            ModerationReason.CreateIfNotBlank(reason).ShouldSucceed(), At, new DirectMessageOutcome.Sent());
        return (await this._env.Run(BanHandoff<GrimoireRuntime>.ExpectBan(Guild, Target, claim))).ShouldSucceed();
    }

    [Fact]
    public async Task ABanFromTheCommand_IsRecordedWithItsClaim_AndWakesTheCommand()
    {
        var pending = await this.Claimed();

        await this.Handle().ShouldSucceed();

        this._env.Journal.Entries.ShouldNotContain(Audit);
        (Value(this.Parameters, "Actor"), Value(this.Parameters, "At"), Value(this.Parameters, "Reason"),
            Value(this.Parameters, "Type")).ShouldBe(((object?)(long)Moderator.Value, (object?)At, (object?)"spam",
            (object?)(int)SinType.Ban));
        (await this._env.Run(BanHandoff<GrimoireRuntime>.AwaitRecorded(pending, TimeSpan.Zero))).ShouldSucceed()
            .ShouldBeSome().ShouldBe(SinNumber);
        (Field(this.Logged, "Sin Id"), Field(this.Logged, "Moderator"), Field(this.Logged, "Notified"))
            .ShouldBe(("**7**", "<@30>", "By DM"));
        this._env.GuildLog.Sent.Single().At.ShouldBe(At);
        this.Source.ShouldBe("command");
    }

    /// <summary>MOD-27, MOD-28: a client ban, attributed by the audit log.</summary>
    [Fact]
    public async Task AClientBan_IsRecordedFromTheAuditLog_AtTheHandlersTime()
    {
        this._env.Discord.HasAuditLog(Guild, AuditLogAction.Ban,
            new AuditLogSnapshot(Target, new UserId(31), Some("manual")));

        await this.Handle().ShouldSucceed();

        (Value(this.Parameters, "Actor"), Value(this.Parameters, "Reason"), Value(this.Parameters, "At"))
            .ShouldBe(((object?)31L, (object?)"manual", (object?)this._env.Clock.Now));
        Field(this.Logged, "Moderator").ShouldBe("<@31>");
        FieldNames(this.Logged).ShouldNotContain("Notified");
        this.Source.ShouldBe("audit_log");
    }

    [Fact]
    public async Task AnAuditEntry_ThatNamesNobody_IsTheSystem()
    {
        this._env.Discord.HasAuditLog(Guild, AuditLogAction.Ban, new AuditLogSnapshot(Target, None, None));

        await this.Handle().ShouldSucceed();

        Value(this.Parameters, "Actor").ShouldBeNull();
        Value(this.Parameters, "Reason").ShouldBeNull();
    }

    /// <summary>KI-08, M-10: no entry for this user, so the system, with the ban's own reason.</summary>
    [Fact]
    public async Task AnUnattributedBan_KeepsTheBansReason()
    {
        this._env.Discord.HasAuditLog(Guild, AuditLogAction.Ban, new AuditLogSnapshot(new UserId(99), new UserId(31), None));
        this._env.Discord.Has(new BanSnapshot(Target, Some("spam bot")), Guild);

        await this.Handle().ShouldSucceed();

        this._env.Journal.Entries.ShouldContain(GetBan);
        (Value(this.Parameters, "Actor"), Value(this.Parameters, "Reason")).ShouldBe((null, (object?)"spam bot"));
        FieldNames(this.Logged).ShouldNotContain("Moderator");
        this.Source.ShouldBe("unattributed");
    }

    /// <summary>MOD-29: no View Audit Log reports the issue, and the ban is still recorded.</summary>
    [Fact]
    public async Task NoViewAuditLog_ReportsTheIssue_AndStillRecords()
    {
        this._env.Discord.Fails("Discord.FindAuditLogEntry", FakeDiscord.MissingPermission(Guild, "View Audit Log"));

        await this.Handle().ShouldSucceed();

        this._env.GuildIssues.Reported.ShouldHaveSingleItem();
        this._env.Journal.Entries.ShouldContain(Insert);
        Value(this.Parameters, "Actor").ShouldBeNull();
        var entry = this._env.Log.Entries.ShouldHaveSingleItem();
        (entry.Level, entry.Category, entry.Template).ShouldBe((LogLevel.Information, "Grimoire.Moderation",
            "Could not read the audit log in guild {GuildId}: {Reason}"));
    }

    [Fact]
    public async Task AFailedIssueReport_IsLogged_AndTheBanStillRecorded()
    {
        this._env.Discord.Fails("Discord.FindAuditLogEntry", FakeDiscord.MissingPermission(Guild, "View Audit Log"));
        this._env.GuildIssues.Fails = new Unavailable("down");

        await this.Handle().ShouldSucceed();

        this._env.Log.Entries.Select(entry => entry.Template)
            .ShouldContain("Could not report the audit log issue to guild {GuildId}: {Reason}");
        this._env.Journal.Entries.ShouldContain(Insert);
    }

    [Fact]
    public async Task AuditAndBanLookupsDown_StillRecord_AsTheSystem_WithNoReason()
    {
        this._env.Discord.Fails("Discord.FindAuditLogEntry", FakeDiscord.Outage("Discord.FindAuditLogEntry"));
        this._env.Discord.Fails("Discord.GetBan", FakeDiscord.Outage("Discord.GetBan"));

        await this.Handle().ShouldSucceed();

        (Value(this.Parameters, "Actor"), Value(this.Parameters, "Reason")).ShouldBe((null, null));
        this._env.GuildIssues.Reported.ShouldBeEmpty();
        this._env.Log.Entries.ShouldHaveSingleItem().Template
            .ShouldBe("Could not read the audit log in guild {GuildId}: {Reason}");
    }

    [Fact]
    public async Task AReasonOver1000_IsLeftOut_NotTheBan()
    {
        this._env.Discord.HasAuditLog(Guild, AuditLogAction.Ban,
            new AuditLogSnapshot(Target, new UserId(31), Some(new string('a', 1001))));

        await this.Handle().ShouldSucceed();

        Value(this.Parameters, "Reason").ShouldBeNull();
        var entry = this._env.Log.Entries.ShouldHaveSingleItem();
        (entry.Level, entry.Template).ShouldBe((LogLevel.Information,
            "Left out an unusable ban reason in guild {GuildId}: {Reason}"));
    }

    /// <summary>MOD-31: nothing happens, and a claim is left for its 2 minutes.</summary>
    [Fact]
    public async Task WithModerationOff_NothingHappens()
    {
        this._env.Settings.Has(Guild, new ModuleStates { Moderation = false });
        await this.Claimed();

        await this.Handle().ShouldSucceed();

        this._env.Database.Calls.ShouldBeEmpty();
        this._env.Journal.Entries.ShouldNotContain("handoff TakeBan");
    }

    /// <summary>The event boundary reports it; the waiting command shows "Not recorded yet".</summary>
    [Fact]
    public async Task AnInsertFailure_Fails_AndDoesntWakeTheCommand()
    {
        await this.Claimed();
        this._env.Database.Fails("Sins.Insert", new Unavailable("The database could not be reached."));

        (await this.Handle()).ShouldFail().ShouldBeOfType<Unavailable>();

        this._env.Journal.Entries.ShouldNotContain("handoff Recorded");
        this._env.GuildLog.Sent.ShouldBeEmpty();
    }

    private string Source => (string)this._env.Telemetry.Counts
        .Single(count => count.Counter == Counter.BansRecorded).Tags.Find(TelemetryNames.BanSource).ShouldBeSome();
}

/// <summary>The unban event (KI-09, spec 3.3 section 2.2).</summary>
public sealed class BanRemovedTests
{
    private readonly TestEnv _env = new();

    public BanRemovedTests() => this._env.Settings.Has(Guild, new ModuleStates { Moderation = true });

    private Task<Fin<LanguageExt.Unit>> Handle() => this._env.Run(BanRemoved<GrimoireRuntime>.Handle(Guild, Target));

    private BanRemovedTests ABanSin(long? bannedBy = 30)
    {
        this._env.Database.Returns(SinSql.LatestBanName, new SinSql.LatestBanRow(SinNumber.Value, bannedBy));
        return this;
    }

    private DSharpPlus.Entities.DiscordEmbed Logged =>
        this._env.GuildLog.Sent.ShouldHaveSingleItem().Message.Embeds.ShouldHaveSingleItem();

    [Fact]
    public async Task AnUnbanFromTheCommand_NamesItsModerator_WithoutTheAuditLog()
    {
        this.ABanSin();
        await this._env.Run(BanHandoff<GrimoireRuntime>.ExpectUnban(Guild, Target, new ModeratorId(31)));

        await this.Handle().ShouldSucceed();

        this._env.Journal.Entries.ShouldNotContain("discord Discord.FindAuditLogEntry");
        (Field(this.Logged, "Sin Id"), Field(this.Logged, "Banned by"), Field(this.Logged, "Unbanned by"))
            .ShouldBe(("**7**", "<@30>", "<@31>"));
    }

    [Fact]
    public async Task AClientUnban_IsAttributedByTheAuditLog()
    {
        this.ABanSin();
        this._env.Discord.HasAuditLog(Guild, AuditLogAction.Unban, new AuditLogSnapshot(Target, new UserId(32), None));

        await this.Handle().ShouldSucceed();

        Field(this.Logged, "Unbanned by").ShouldBe("<@32>");
    }

    [Fact]
    public async Task AnUnreadableAuditLog_LeavesOutWhoUnbanned()
    {
        this.ABanSin(bannedBy: null);
        this._env.Discord.Fails("Discord.FindAuditLogEntry", FakeDiscord.MissingPermission(Guild, "View Audit Log"));

        await this.Handle().ShouldSucceed();

        FieldNames(this.Logged).ShouldBe(["User", "Sin Id"]);
    }

    /// <summary>MOD-35: nothing to log, but the claim is still taken, so it can't linger.</summary>
    [Fact]
    public async Task NoBanSin_LogsNothing_ButTakesTheClaim()
    {
        this._env.Database.Returns<SinSql.LatestBanRow>(SinSql.LatestBanName);
        await this._env.Run(BanHandoff<GrimoireRuntime>.ExpectUnban(Guild, Target, new ModeratorId(31)));

        await this.Handle().ShouldSucceed();

        this._env.GuildLog.Sent.ShouldBeEmpty();
        (await this._env.Run(BanHandoff<GrimoireRuntime>.TakeUnban(Guild, Target))).ShouldSucceed().IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task WithModerationOff_NothingHappens()
    {
        this._env.Settings.Has(Guild, new ModuleStates { Moderation = false });
        this.ABanSin();

        await this.Handle().ShouldSucceed();

        this._env.Database.Calls.ShouldBeEmpty();
        this._env.GuildLog.Sent.ShouldBeEmpty();
    }
}

/// <summary>The live handoff's tables (spec 3.3, section 3.5, MOD-12): in-process, so a unit test.</summary>
public sealed class LiveBanHandoffIOTests
{
    private readonly ManualTime _time = new();
    private readonly LiveBanHandoffIO _handoff;

    public LiveBanHandoffIOTests() => this._handoff = new LiveBanHandoffIO(this._time);

    private static BanClaim Claim => new(new ModeratorId(30), None, At, new DirectMessageOutcome.Sent());

    private static A Run<A>(IO<A> io) => io.Run();

    [Fact]
    public void AClaim_IsTakenOnce()
    {
        var pending = Run(this._handoff.ExpectBan(Guild, Target, Claim));

        Run(this._handoff.TakeBan(Guild, Target)).ShouldBeSome().ShouldBeSameAs(pending);
        Run(this._handoff.TakeBan(Guild, Target)).IsNone.ShouldBeTrue();
    }

    /// <summary>An entry older than 2 minutes lost its event, so it isn't pinned on a later ban.</summary>
    [Fact]
    public void AStaleClaim_IsNotTaken()
    {
        Run(this._handoff.ExpectBan(Guild, Target, Claim));
        this._time.Advance(TimeSpan.FromMinutes(2));

        Run(this._handoff.TakeBan(Guild, Target)).IsNone.ShouldBeTrue();
    }

    [Fact]
    public void ACancelledClaim_IsGone()
    {
        Run(this._handoff.ExpectUnban(Guild, Target, new ModeratorId(30)));
        Run(this._handoff.CancelUnban(Guild, Target));

        Run(this._handoff.TakeUnban(Guild, Target)).IsNone.ShouldBeTrue();
    }

    [Fact]
    public void ClaimsInTwoGuilds_DontCollide()
    {
        Run(this._handoff.ExpectUnban(Guild, Target, new ModeratorId(30)));
        Run(this._handoff.ExpectUnban(new GuildId(11), Target, new ModeratorId(31)));

        Run(this._handoff.TakeUnban(Guild, Target)).ShouldBe(Some(new ModeratorId(30)));
        Run(this._handoff.TakeUnban(new GuildId(11), Target)).ShouldBe(Some(new ModeratorId(31)));
    }

    [Fact]
    public async Task AwaitRecorded_ReturnsTheSin_OnceTheEventRecordsIt()
    {
        using var linked = LinkedEnvIO.To(TestContext.Current.CancellationToken);
        var pending = Run(this._handoff.ExpectBan(Guild, Target, Claim));
        var waiting = this._handoff.AwaitRecorded(pending, TimeSpan.FromSeconds(5)).RunAsync(linked.Env).AsTask();

        Run(this._handoff.Recorded(pending, SinNumber));

        (await waiting).ShouldBe(Some(SinNumber));
    }

    [Fact]
    public async Task AwaitRecorded_IsNone_AfterTheTimeout()
    {
        using var linked = LinkedEnvIO.To(TestContext.Current.CancellationToken);
        var pending = Run(this._handoff.ExpectBan(Guild, Target, Claim));

        (await this._handoff.AwaitRecorded(pending, TimeSpan.FromMilliseconds(10)).RunAsync(linked.Env)).IsNone
            .ShouldBeTrue();
    }

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = At;

        public override DateTimeOffset GetUtcNow() => this._now;

        public void Advance(TimeSpan by) => this._now += by;
    }
}

/// <summary>A pending ban for tests that need one without a runtime.</summary>
internal static class BanAddedTestClaims
{
    public static PendingBan Pending() =>
        new LiveBanHandoffIO(TimeProvider.System)
            .ExpectBan(Guild, Target, new BanClaim(new ModeratorId(Moderator.Value), None, At,
                new DirectMessageOutcome.Sent()))
            .Run();
}
