// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation;
using Grimoire.Features.Moderation.Warn;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using Microsoft.Extensions.Logging;
using static Grimoire.UnitTests.Features.Moderation.Warn.WarnFixture;
using static Grimoire.UnitTests.Functional.Fakes.CommandCall;

namespace Grimoire.UnitTests.Features.Moderation.Warn;

/// <summary>The whole /Warn effect against the fake runtime.</summary>
public sealed class WarnUserTests
{
    private const string GetMember = "discord Discord.GetMember";
    private const string Insert = "db Sins.Insert";
    private const string SendDm = "discord Discord.SendDirectMessage";

    private readonly TestEnv _env = new();

    public WarnUserTests()
    {
        this._env.Database.Returns("Sins.Insert", SinNumber);
        this._env.ThreadLocks.Has(Guild);
    }

    private string DmTag =>
        (string)
            this
                ._env.Telemetry.Counts.ShouldHaveSingleItem()
                .Tags.Find(ModerationTelemetry.ModerationDm)
                .ShouldBeSome();

    private Task<Fin<Reply>> Warn(UserSnapshot target, string reason = "be nice") =>
        this._env.Run(WarnUser<CommandRuntime>.Run(Request(target, reason)));

    private WarnUserTests AMember(UserSnapshot user)
    {
        this._env.Discord.Has(MemberOf(user));
        return this;
    }

    [Fact]
    public async Task AMember_IsLookedUp_ThenTheSinRecorded_ThenDmed()
    {
        var target = User(Target);
        this.AMember(target);

        var reply = await this.Warn(target).ShouldSucceed();

        this._env.Journal.Entries.ShouldBe([GetMember, Insert, SendDm]);
        Field(reply.Embed, "Sin Id").ShouldBe("**7**");
        Field(reply.Embed, "Notified").ShouldBe("By DM");
        var (user, message) = this._env.Discord.DirectMessages.ShouldHaveSingleItem();
        user.ShouldBe(Target);
        message
            .Embeds.ShouldHaveSingleItem()
            .Description.ShouldBe("You have been warned in **Test Server** by <@30> for be nice");
        this.DmTag.ShouldBe("sent");
    }

    [Fact]
    public async Task TheReply_IsLoggedToTheModLog_AtTheCommandsTime()
    {
        this.AMember(User(Target));

        var reply = await this.Warn(User(Target)).ShouldSucceed();

        var log = reply.Log.ShouldBeSome();
        (log.Guild, log.Type, log.At).ShouldBe((Guild, GuildLogType.Moderation, At));
        log.Message.Embeds.ShouldHaveSingleItem()
            .Fields!.Select(field => field.Value)
            .ShouldBe(reply.Embed.Fields!.Select(field => field.Value));
    }

    [Fact]
    public async Task TheSin_IsAWarn_ByTheModerator_AtTheCommandsTime()
    {
        this.AMember(User(Target));

        await this.Warn(User(Target)).ShouldSucceed();

        var parameters = this._env.Database.Calls.ShouldHaveSingleItem().Parameters!;
        Value(parameters, "User").ShouldBe(Target);
        Value(parameters, "Guild").ShouldBe(Guild);
        Value(parameters, "Actor").ShouldBe((long)Moderator.Value);
        Value(parameters, "Type").ShouldBe((int)SinType.Warn);
        Value(parameters, "At").ShouldBe(At);
        Value(parameters, "Reason").ShouldBe("be nice");
    }

    [Fact]
    public async Task AUserNotInTheServer_IsWarned_WithoutADm()
    {
        var reply = await this.Warn(User(Target)).ShouldSucceed();

        this._env.Journal.Entries.ShouldBe([GetMember, Insert]);
        Field(reply.Embed, "Notified").ShouldBe("No: they aren't in the server");
        this.DmTag.ShouldBe("not_in_server");
    }

    /// <summary>No lookup and no DM for a bot, and nothing logged or alerted about it.</summary>
    [Fact]
    public async Task ABot_IsWarned_WithNoLookup_AndNoDm()
    {
        var bot = User(Target, true);
        this.AMember(bot);

        var reply = await this.Warn(bot).ShouldSucceed();

        this._env.Journal.Entries.ShouldBe([Insert]);
        Field(reply.Embed, "Notified").ShouldBe("No: bots can't receive DMs");
        this._env.Log.Entries.ShouldBeEmpty();
        this._env.Alerts.Sent.ShouldBeEmpty();
        this.DmTag.ShouldBe("bot");
    }

    /// <summary>Closed DMs are the member's choice, so no alert and no guild issue.</summary>
    [Fact]
    public async Task ClosedDms_StillWarn_AndSaySo()
    {
        this.AMember(User(Target));
        this._env.Discord.Fails(
            "Discord.SendDirectMessage",
            new Forbidden("Cannot send messages to this user")
        );

        var reply = await this.Warn(User(Target)).ShouldSucceed();

        Field(reply.Embed, "Notified").ShouldBe("No: their DMs are closed");
        this._env.Alerts.Sent.ShouldBeEmpty();
        this._env.GuildIssues.Reported.ShouldBeEmpty();
        this._env.Log.Entries.ShouldAllBe(entry => entry.Level == LogLevel.Debug);
        this.DmTag.ShouldBe("refused");
    }

    [Fact]
    public async Task ADmOutage_StillWarns_WithAWarningLog_AndNoAlert()
    {
        this.AMember(User(Target));
        this._env.Discord.Fails(
            "Discord.SendDirectMessage",
            FakeDiscord.Outage("Discord.SendDirectMessage")
        );

        var reply = await this.Warn(User(Target)).ShouldSucceed();

        Field(reply.Embed, "Notified").ShouldBe("No: the DM couldn't be sent");
        this._env.Log.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Warning);
        this._env.Alerts.Sent.ShouldBeEmpty();
        this._env.Journal.Entries.Count(entry => entry == SendDm)
            .ShouldBe(1, "a DM is never retried (Q25)");
        this.DmTag.ShouldBe("failed");
    }

    /// <summary>The step alerts on a defect it catches, which the boundary never sees.</summary>
    [Fact]
    public async Task ADmDefect_StillWarns_WithAnErrorLog_AndAWarningAlert()
    {
        this.AMember(User(Target));
        this._env.Discord.Fails(
            "Discord.SendDirectMessage",
            Error.New(new InvalidOperationException("boom"))
        );

        var reply = await this.Warn(User(Target)).ShouldSucceed();

        Field(reply.Embed, "Notified").ShouldBe("No: the DM couldn't be sent");
        this._env.Log.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Error);
        var alert = this._env.Alerts.Sent.ShouldHaveSingleItem();
        (alert.Type, alert.Severity, alert.Discriminator, alert.Guild).ShouldBe(
            (
                AlertType.ModerationDirectMessageFailure,
                AlertSeverity.Warning,
                Some("warn"),
                Some(Guild)
            )
        );
        alert.Exception.ShouldBeSome().ShouldBeOfType<InvalidOperationException>();
    }

    [Fact]
    public async Task ALookupOutage_FailsTheWarn_BeforeAnythingIsRecorded()
    {
        this._env.Discord.Fails("Discord.GetMember", FakeDiscord.Outage("Discord.GetMember"));

        (await this.Warn(User(Target)).ShouldFail()).ShouldBeOfType<Unavailable>();

        this._env.Journal.Entries.ShouldNotContain(Insert);
        this._env.Journal.Entries.ShouldAllBe(entry => entry == GetMember);
    }

    [Fact]
    public async Task AnInsertOutage_FailsTheWarn_OnceAndWithoutADm()
    {
        this.AMember(User(Target));
        this._env.Database.Fails(
            "Sins.Insert",
            new Unavailable("The database could not be reached.")
        );

        (await this.Warn(User(Target)).ShouldFail()).ShouldBeOfType<Unavailable>();

        this._env.Journal.Entries.ShouldBe([GetMember, Insert]);
        this._env.Discord.DirectMessages.ShouldBeEmpty();
    }

    [Fact]
    public async Task TheCounter_NamesTheAction()
    {
        this.AMember(User(Target));

        await this.Warn(User(Target)).ShouldSucceed();

        var (counter, tags) = this._env.Telemetry.Counts.ShouldHaveSingleItem();
        counter.ShouldBe(Counter.ModerationActions);
        tags.Find(ModerationTelemetry.ModerationAction).ShouldBeSome().ShouldBe("warn");
    }

    /// <summary>Runs /Warn through the boundary, with the real Validate and Run.</summary>
    private Task<Fin<CommandOutcome>> RunCommand(Invocation invocation, WarnInput input) =>
        this._env.Run(
            CommandBoundary<CommandRuntime>.Run(
                invocation,
                Eff<CommandRuntime, Privacy>.Pure(Privacy.Public),
                call => WarnRequest.Validate(call, input),
                WarnUser<CommandRuntime>.Run,
                Module.Moderation
            )
        );

    private WarnUserTests ModerationIs(bool on)
    {
        this._env.Settings.Has(Guild, new ModuleStates { Moderation = on });
        return this;
    }

    [Fact]
    public async Task TheCommand_DefersPublicly_RepliesWithTheEmbed_ThenPostsItToTheModLog()
    {
        this.ModerationIs(true).AMember(User(Target));

        (await this.RunCommand(Slash, Input(User(Target))))
            .ShouldSucceed()
            .ShouldBe(CommandOutcome.Success);

        this._env.Command.Calls[0].ShouldBe(new Deferred(Delivery.Public));
        var replied = this._env.Command.Calls[1].ShouldBeOfType<Replied>();
        Field(replied.Embed, "Notified").ShouldBe("By DM");
        this._env.Journal.Entries.ShouldBe([
            "index Enforces",
            "settings.read Modules",
            "deferred",
            GetMember,
            Insert,
            SendDm,
            "replied",
            "guild log gate Moderation",
            "guild log",
        ]);
        var root = this._env.Telemetry.Spans.Single(span => span.Operation.IsRoot);
        root.Tagged.Find(ModerationTelemetry.ModerationDm).ShouldBeSome().ShouldBe("sent");
    }

    /// <summary>Refused before the defer, so nothing is recorded.</summary>
    [Fact]
    public async Task ABlankReason_IsRefusedBeforeTheDefer()
    {
        this.ModerationIs(true);

        (await this.RunCommand(Slash, Input(User(Target), "  ")))
            .ShouldSucceed()
            .ShouldBe(CommandOutcome.Invalid);

        var refused = this._env.Command.Calls.ShouldHaveSingleItem().ShouldBeOfType<Refused>();
        (refused.Delivery, refused.Embed.Description).ShouldBe(
            (Delivery.Ephemeral, "The reason can't be empty.")
        );
        this._env.Journal.Entries.ShouldNotContain(Insert);
    }

    [Fact]
    public async Task AnInsertOutage_GetsTheGenericReply_AndAnUrgentAlert()
    {
        this.ModerationIs(true).AMember(User(Target));
        this._env.Database.Fails(
            "Sins.Insert",
            new Unavailable("The database could not be reached.")
        );

        (await this.RunCommand(Slash, Input(User(Target))))
            .ShouldSucceed()
            .ShouldBe(CommandOutcome.Unavailable);

        this._env.Alerts.Sent.ShouldHaveSingleItem().Type.ShouldBe(AlertType.Unavailable);
        this._env.Command.Calls.Last()
            .ShouldBeOfType<Refused>()
            .Embed.Description!.ShouldContain(FakeTelemetry.Id);
        this._env.Discord.DirectMessages.ShouldBeEmpty();
    }

    /// <summary>The gate runs before validation, so only its message is shown.</summary>
    [Fact]
    public async Task WithModerationOff_OnlyTheGatesRefusalIsShown()
    {
        this.ModerationIs(false);

        (await this.RunCommand(Slash, Input(User(Moderator), " ")))
            .ShouldSucceed()
            .ShouldBe(CommandOutcome.Forbidden);

        this._env.Command.Calls.ShouldHaveSingleItem()
            .ShouldBeOfType<Refused>()
            .Embed.Description.ShouldBe("This module is disabled in this server.");
    }

    private static object? Value(object parameters, string name) =>
        parameters.GetType().GetProperty(name)!.GetValue(parameters);
}
