// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Ban;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Features.Moderation.ModerationFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;
using static Grimoire.UnitTests.Functional.Fakes.CommandCall;

namespace Grimoire.UnitTests.Features.Moderation.Ban;

/// <summary>The whole /Ban effect against the fake runtime.</summary>
public sealed class BanUserTests
{
    private const string GetMember = "discord Discord.GetMember";
    private const string ReadModeration = "settings.read Moderation";
    private const string SendDm = "discord Discord.SendDirectMessage";
    private const string Expect = "handoff ExpectBan";
    private const string BanCall = "discord Discord.Ban";
    private const string Await = "handoff AwaitRecorded";
    private const string Cancel = "handoff CancelBan";

    private readonly TestEnv _env = new();

    public BanUserTests()
    {
        this._env.Settings.Has(Guild, new ModerationConfig { MuteRole = MuteRole });
    }

    private static BanRequest Request(UserSnapshot target, string? reason = "spam") =>
        BanRequest.Validate(Slash("Ban"), new BanInput(Call(), target, reason)).ShouldSucceed();

    private Task<Fin<Reply>> Ban(UserSnapshot target, string? reason = "spam") =>
        this._env.Run(BanUser<CommandRuntime>.Run(Request(target, reason)));

    private BanUserTests AMember(MemberSnapshot member)
    {
        this._env.Discord.Has(member);
        return this;
    }

    [Fact]
    public async Task AMember_IsRanked_Dmed_Claimed_Banned_ThenAwaited()
    {
        this.AMember(Member(Target, 10));
        this._env.BanHandoff.RecordsWith(SinNumber);

        var reply = await this.Ban(User(Target)).ShouldSucceed();

        this._env.Journal.Entries.ShouldBe([
            GetMember,
            ReadModeration,
            SendDm,
            Expect,
            BanCall,
            Await,
        ]);
        reply.Embed.Author!.Name.ShouldBe("Banned");
        (
            Field(reply.Embed, "Sin Id"),
            Field(reply.Embed, "Moderator"),
            Field(reply.Embed, "Reason"),
            Field(reply.Embed, "Notified")
        ).ShouldBe(("**7**", "<@30>", "spam", "By DM"));
        reply.Log.IsNone.ShouldBeTrue("the event posts the ban's log");
        var ban = this._env.Discord.Actions.ShouldHaveSingleItem();
        (ban.Kind, ban.Guild, ban.User, ban.Reason).ShouldBe(("ban", Guild, Target, Some("spam")));
        var dm = this
            ._env.Discord.DirectMessages.ShouldHaveSingleItem()
            .Message.Embeds.ShouldHaveSingleItem();
        (dm.Author!.Name, dm.Description).ShouldBe(
            ("Banned", "You have been banned from **Test Server** for spam")
        );
    }

    /// <summary>The claim carries what the event needs to record and log the ban as the command did.</summary>
    [Fact]
    public async Task TheClaim_CarriesTheModerator_TheReason_TheTime_AndTheDm()
    {
        this.AMember(Member(Target, 10));

        await this.Ban(User(Target)).ShouldSucceed();

        var claim = (await this._env.Run(BanHandoff<CommandRuntime>.TakeBan(Guild, Target)))
            .ShouldSucceed()
            .ShouldBeSome()
            .Claim;
        (claim.Moderator, claim.At, claim.Dm).ShouldBe(
            (new ModeratorId(Moderator.Value), At, new DirectMessageOutcome.Sent().As())
        );
        claim.Reason.ShouldBeSome().Value.ShouldBe("spam");
    }

    /// <summary>No rank check, no settings read and no DM for a user who isn't in the server.</summary>
    [Fact]
    public async Task AUserNotInTheServer_IsBanned_WithoutARankCheckOrADm()
    {
        var reply = await this.Ban(User(Target)).ShouldSucceed();

        this._env.Journal.Entries.ShouldBe([GetMember, Expect, BanCall, Await]);
        Field(reply.Embed, "Notified").ShouldBe("No: they aren't in the server");
    }

    /// <summary>Bots are looked up and ranked, but get no DM.</summary>
    [Fact]
    public async Task ABot_IsRanked_ButNotDmed()
    {
        this.AMember(Member(Target, 10, true));

        var reply = await this.Ban(User(Target, true)).ShouldSucceed();

        this._env.Journal.Entries.ShouldBe([GetMember, ReadModeration, Expect, BanCall, Await]);
        Field(reply.Embed, "Notified").ShouldBe("No: bots can't receive DMs");
    }

    [Fact]
    public async Task ARankRefusal_StopsBeforeTheDm()
    {
        this.AMember(Member(Target, 30));

        (await this.Ban(User(Target)))
            .ShouldFail()
            .ShouldBeOfType<Forbidden>()
            .Message.ShouldBe("You can't ban someone ranked at or above you.");

        this._env.Journal.Entries.ShouldBe([GetMember, ReadModeration]);
    }

    /// <summary>Any failure of the ban cancels its claim, so nothing is pinned on a later ban.</summary>
    [Theory]
    [InlineData("forbidden")]
    [InlineData("outage")]
    [InlineData("defect")]
    public async Task AFailedBan_CancelsItsClaim_AndFailsWithTheError(string failure)
    {
        var error = failure switch
        {
            "forbidden" => FakeDiscord.MissingPermission(Guild, "Ban Members"),
            "outage" => FakeDiscord.Outage("Discord.Ban"),
            _ => Error.New(new InvalidOperationException("bug")),
        };
        this._env.Discord.Fails("Discord.Ban", error);

        var result = await this.Ban(User(Target));

        result.ShouldFail();
        this._env.Journal.Entries.ShouldBe([GetMember, Expect, BanCall, Cancel]);
        (await this._env.Run(BanHandoff<CommandRuntime>.TakeBan(Guild, Target)))
            .ShouldSucceed()
            .IsNone.ShouldBeTrue();
    }

    [Fact]
    public async Task ARefusedBan_OfAMemberWhoWasMessaged_SaysSo()
    {
        this.AMember(Member(Target, 10));
        this._env.Discord.Fails("Discord.Ban", FakeDiscord.MissingPermission(Guild, "Ban Members"));

        var error = (await this.Ban(User(Target))).ShouldFail().ShouldBeOfType<Forbidden>();

        error.Message.ShouldEndWith(
            "\n" + ModerationErrors.AlreadySent(BanUser<CommandRuntime>.Action)
        );
        error.Refusal.IsSome.ShouldBeTrue();
    }

    [Fact]
    public async Task ARefusedBan_OfSomeoneNotMessaged_SaysNothingOfADm()
    {
        this.AMember(Member(Target, 10));
        this._env.Discord.Fails(
                "Discord.SendDirectMessage",
                new Forbidden("Cannot send messages to this user")
            )
            .Fails("Discord.Ban", FakeDiscord.MissingPermission(Guild, "Ban Members"));

        (await this.Ban(User(Target)))
            .ShouldFail()
            .Message.ShouldNotContain(ModerationErrors.AlreadySent(BanUser<CommandRuntime>.Action));
    }

    [Fact]
    public async Task ABan_IsNeverRetried()
    {
        this._env.Discord.Fails("Discord.Ban", FakeDiscord.Outage("Discord.Ban"));

        await this.Ban(User(Target));

        this._env.Journal.Entries.Count(entry => entry == BanCall).ShouldBe(1);
    }

    [Fact]
    public async Task ALookupOutage_BansNobody()
    {
        this._env.Discord.Fails("Discord.GetMember", FakeDiscord.Outage("Discord.GetMember"));

        (await this.Ban(User(Target))).ShouldFail().ShouldBeOfType<Unavailable>();

        this._env.Discord.Actions.ShouldBeEmpty();
    }

    /// <summary>The event didn't record it in time, so the reply says where it will appear.</summary>
    [Fact]
    public async Task ABanTheEventHasntRecorded_SaysItWillAppearInTheModLog()
    {
        var reply = await this.Ban(User(Target)).ShouldSucceed();

        Field(reply.Embed, "Sin Id").ShouldBe(BanEmbeds.NotRecordedYet);
    }

    [Fact]
    public async Task NoReason_LeavesTheReasonOut_Everywhere()
    {
        this.AMember(Member(Target, 10));

        var reply = await this.Ban(User(Target), null).ShouldSucceed();

        FieldNames(reply.Embed).ShouldNotContain("Reason");
        this._env.Discord.Actions.ShouldHaveSingleItem().Reason.IsNone.ShouldBeTrue();
        this._env.Discord.DirectMessages.ShouldHaveSingleItem()
            .Message.Embeds.ShouldHaveSingleItem()
            .Description.ShouldBe("You have been banned from **Test Server**");
    }

    [Fact]
    public async Task TheBan_IsCounted_WithItsDm()
    {
        await this.Ban(User(Target)).ShouldSucceed();

        var (counter, tags) = this._env.Telemetry.Counts.ShouldHaveSingleItem();
        counter.ShouldBe(Counter.ModerationActions);
        (
            tags.Find(ModerationTelemetry.ModerationAction).ShouldBeSome(),
            tags.Find(ModerationTelemetry.ModerationDm).ShouldBeSome()
        ).ShouldBe(("ban", "not_in_server"));
    }

    /// <summary>Runs /Ban through the boundary, with the real Validate and Run.</summary>
    private Task<Fin<CommandOutcome>> RunCommand(UserSnapshot target)
    {
        this._env.Settings.Has(Guild, new ModuleStates { Moderation = true });
        return this._env.Run(
            CommandBoundary<CommandRuntime>.Run(
                Slash("Ban"),
                Eff<CommandRuntime, Privacy>.Pure(Privacy.Public),
                call => BanRequest.Validate(call, new BanInput(Call(), target, "spam")),
                BanUser<CommandRuntime>.Run,
                Module.Moderation
            )
        );
    }

    [Fact]
    public async Task BanningYourself_IsRefusedBeforeTheDefer()
    {
        (await this.RunCommand(User(Moderator))).ShouldSucceed().ShouldBe(CommandOutcome.Invalid);

        var refused = this._env.Command.Calls.ShouldHaveSingleItem().ShouldBeOfType<Refused>();
        (refused.Delivery, refused.Embed.Description).ShouldBe(
            (Delivery.Ephemeral, "You can't ban yourself.")
        );
    }

    /// <summary>A rank refusal comes after the defer, and is still private.</summary>
    [Fact]
    public async Task ARankRefusal_IsPrivate_AndRaisesNoGuildIssue()
    {
        this.AMember(Member(Target, 30));

        (await this.RunCommand(User(Target))).ShouldSucceed().ShouldBe(CommandOutcome.Forbidden);

        this._env.Command.Calls.Last()
            .ShouldBeOfType<Refused>()
            .Delivery.ShouldBe(Delivery.Ephemeral);
        this._env.GuildIssues.Reported.ShouldBeEmpty();
        this._env.Discord.Actions.ShouldBeEmpty();
    }

    [Fact]
    public async Task TheRootSpan_SaysWhenTheEventWasTooLate()
    {
        (await this.RunCommand(User(Target))).ShouldSucceed().ShouldBe(CommandOutcome.Success);

        this._env.Telemetry.Spans.Single(span => span.Operation.IsRoot)
            .Tagged.Find(ModerationTelemetry.HandoffResult)
            .ShouldBeSome()
            .ShouldBe("timed_out");
    }

    [Fact]
    public async Task TheRootSpan_SaysWhetherTheEventRecordedTheBanInTime()
    {
        this._env.BanHandoff.RecordsWith(SinNumber);

        (await this.RunCommand(User(Target))).ShouldSucceed().ShouldBe(CommandOutcome.Success);

        this._env.Telemetry.Spans.Single(span => span.Operation.IsRoot)
            .Tagged.Find(ModerationTelemetry.HandoffResult)
            .ShouldBeSome()
            .ShouldBe("recorded");
    }
}

/// <summary>The whole /Unban effect.</summary>
public sealed class UnbanUserTests
{
    private readonly TestEnv _env = new();

    private Task<Fin<Reply>> Unban() =>
        this._env.Run(
            UnbanUser<CommandRuntime>.Run(
                UnbanRequest
                    .Validate(Slash("Unban"), new UnbanInput(Call(), User(Target)))
                    .ShouldSucceed()
            )
        );

    [Fact]
    public async Task ABannedUser_IsClaimed_ThenUnbanned()
    {
        this._env.Discord.Has(new BanSnapshot(Target, None), Guild);

        var reply = await this.Unban().ShouldSucceed();

        this._env.Journal.Entries.ShouldBe(["handoff ExpectUnban", "discord Discord.Unban"]);
        reply.Embed.Author!.Name.ShouldBe("Unbanned");
        (Field(reply.Embed, "User"), Field(reply.Embed, "Moderator")).ShouldBe(("<@40>", "<@30>"));
        reply.Log.IsNone.ShouldBeTrue("the event posts the unban's log");
        (await this._env.Run(BanHandoff<CommandRuntime>.TakeUnban(Guild, Target)))
            .ShouldSucceed()
            .ShouldBeSome()
            .ShouldBe(new ModeratorId(Moderator.Value));
    }

    /// <summary>Someone not banned is NotFound, with its own wording, and the claim is cancelled.</summary>
    [Fact]
    public async Task SomeoneNotBanned_IsNotFound_AndTheClaimCancelled()
    {
        (await this.Unban())
            .ShouldFail()
            .ShouldBeOfType<NotFound>()
            .Message.ShouldBe("someone was not unbanned because user is not banned.");

        this._env.Journal.Entries.Last().ShouldBe("handoff CancelUnban");
        (await this._env.Run(BanHandoff<CommandRuntime>.TakeUnban(Guild, Target)))
            .ShouldSucceed()
            .IsNone.ShouldBeTrue();
    }

    /// <summary>A refused or failed unban leaves no claim to credit a later outside unban.</summary>
    [Theory]
    [InlineData("forbidden")]
    [InlineData("outage")]
    public async Task AFailedUnban_CancelsItsClaim_AndKeepsItsError(string failure)
    {
        Error error =
            failure == "forbidden"
                ? FakeDiscord.MissingPermission(Guild, "Ban Members")
                : FakeDiscord.Outage("Discord.Unban");
        this._env.Discord.Fails("Discord.Unban", error);

        (await this.Unban()).ShouldFail().ShouldBe(error);

        this._env.Journal.Entries.ShouldBe([
            "handoff ExpectUnban",
            "discord Discord.Unban",
            "handoff CancelUnban",
        ]);
    }

    [Fact]
    public async Task AnUnban_IsCounted_WithNoDm()
    {
        this._env.Discord.Has(new BanSnapshot(Target, None), Guild);

        await this.Unban().ShouldSucceed();

        var tags = this._env.Telemetry.Counts.ShouldHaveSingleItem().Tags;
        (
            tags.Find(ModerationTelemetry.ModerationAction).ShouldBeSome(),
            tags.Find(ModerationTelemetry.ModerationDm).ShouldBeSome()
        ).ShouldBe(("unban", "none"));
    }
}
