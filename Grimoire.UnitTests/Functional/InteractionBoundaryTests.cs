// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.Settings.Domain.Documents;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;

namespace Grimoire.UnitTests.Functional;

/// <summary>The interaction boundary: gate, permission, call, act, answer, and how each failure ends.</summary>
public sealed class InteractionBoundaryTests
{
    private static readonly Answer _answer = new Answer.Update(
        new DiscordInteractionResponseBuilder().WithContent("done")
    );

    private readonly TestEnv _env = new();
    private readonly FakeInteractionIO _io;
    private Option<ModeratorCall> _called;

    public InteractionBoundaryTests()
    {
        this._io = new FakeInteractionIO(this._env.Journal);
        CallFixture.Seed(this._env.Discord);
        this._env.Settings.Has(CallFixture.Guild, new ModuleStates { Commands = true });
    }

    private static Interaction Pressed(DiscordPermissions permissions, bool inGuild = true) =>
        new(
            CallFixture.Slash("interaction probe") with
            {
                Permissions = permissions,
                Guild = inGuild ? Some(CallFixture.Guild) : None,
                CreatedAt = TestEnv.Start,
            },
            new InteractionId("cc", "probe", "t"),
            InteractionSource.Component,
            true,
            [],
            [],
            Some(CallFixture.TheModerator)
        );

    private Task<Fin<CommandOutcome>> Run(
        Func<Interaction, ModeratorCall, Eff<GrimoireRuntime, Answer>> act,
        DiscordPermissions? permissions = null,
        bool inGuild = true
    ) =>
        this._env.Run(
            InteractionBoundary<GrimoireRuntime>.Run(
                Pressed(
                    permissions ?? new DiscordPermissions(DiscordPermission.ManageGuild),
                    inGuild
                ),
                this._io,
                new InteractionRoute<GrimoireRuntime>(
                    "probe",
                    Module.Commands,
                    DiscordPermission.ManageGuild,
                    (interaction, call) =>
                    {
                        this._called = call;
                        return act(interaction, call);
                    }
                )
            )
        );

    private static Eff<GrimoireRuntime, Answer> Answers(Interaction _, ModeratorCall __) =>
        Eff<GrimoireRuntime, Answer>.Pure(_answer);

    [Fact]
    public async Task AnAllowedPress_ActsWithTheModeratorCall_AndSendsTheAnswer()
    {
        (await this.Run(Answers)).ShouldSucceed().ShouldBe(CommandOutcome.Success);

        this._called.ShouldBeSome().Acting.Invoker.User.Id.ShouldBe(CallFixture.Moderator);
        this._io.Answers.ShouldBe([_answer]);
        this._io.Refusals.ShouldBeEmpty();
        this._env.Telemetry.Spans.ShouldContain(span =>
            span.Operation.Kind == OperationKind.Interaction
        );
    }

    [Fact]
    public async Task Administrator_HoldsEveryPermission() =>
        (await this.Run(Answers, new DiscordPermissions(DiscordPermission.Administrator)))
            .ShouldSucceed()
            .ShouldBe(CommandOutcome.Success);

    [Fact]
    public async Task WithoutThePermission_ItIsRefused_BeforeActing()
    {
        (await this.Run(Answers, DiscordPermissions.None))
            .ShouldSucceed()
            .ShouldBe(CommandOutcome.Forbidden);

        this._called.IsNone.ShouldBeTrue();
        this._io.Refusals.ShouldHaveSingleItem()
            .Description.ShouldBe("You need the Manage Server permission to do this.");
        this._env.Alerts.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task AModuleSwitchedOff_IsRefused()
    {
        this._env.Settings.Has(CallFixture.Guild, new ModuleStates());

        (await this.Run(Answers)).ShouldSucceed().ShouldBe(CommandOutcome.Forbidden);

        this._called.IsNone.ShouldBeTrue();
        this._io.Refusals.ShouldHaveSingleItem()
            .Description.ShouldBe("This module is disabled in this server.");
    }

    [Fact]
    public async Task OutsideAGuild_IsADefect_AlertedAndAnsweredGenerically()
    {
        (await this.Run(Answers, inGuild: false)).ShouldSucceed().ShouldBe(CommandOutcome.Defect);

        var alert = this._env.Alerts.Sent.ShouldHaveSingleItem();
        alert.Severity.ShouldBe(AlertSeverity.Urgent);
        alert.Discriminator.ShouldBe("interaction probe");
        alert.Message.ShouldBe(
            $"Encountered exception while answering interaction probe [Id `{FakeTelemetry.Id}`]"
        );
        alert
            .Exception.ShouldBeSome()
            .Message.ShouldBe("Interaction probe came from outside a guild.");
        this._io.Refusals.ShouldHaveSingleItem()
            .Description!.ShouldStartWith("Something went wrong.");
    }

    [Fact]
    public async Task ARefusalFromTheAct_IsSentInRed_WithoutAnAlert()
    {
        (await this.Run((_, _) => Eff<GrimoireRuntime, Answer>.Fail(new Invalid("No."))))
            .ShouldSucceed()
            .ShouldBe(CommandOutcome.Invalid);

        this._io.Refusals.ShouldHaveSingleItem().Description.ShouldBe("No.");
        this._io.Answers.ShouldBeEmpty();
        this._env.Alerts.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnActThatThrows_IsAlerted_AndAnsweredGenerically()
    {
        (await this.Run((_, _) => throw new InvalidOperationException("boom")))
            .ShouldSucceed()
            .ShouldBe(CommandOutcome.Defect);

        this._env.Alerts.Sent.ShouldHaveSingleItem().Type.ShouldBe(AlertType.UnhandledException);
        this._io.Refusals.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task AFailedAnswer_IsAWarning_NotRetried()
    {
        this._io.AnswerFails = Error.New("gone");

        (await this.Run(Answers)).ShouldSucceed().ShouldBe(CommandOutcome.Success);

        this._env.Journal.Entries.Count(entry => entry == "answer").ShouldBe(1);
        var alert = this._env.Alerts.Sent.ShouldHaveSingleItem();
        alert.Type.ShouldBe(AlertType.InteractionAnswerFailure);
        alert.Discriminator.ShouldBe("interaction probe");
        alert.Message.ShouldBe("Interaction probe: the answer failed: gone");
    }

    [Fact]
    public async Task AFailedLogPost_AfterTheAnswer_IsAWarning()
    {
        this._env.GuildLog.Fails = Error.New("full");
        var log = new GuildLogMessage(
            CallFixture.Guild,
            GuildLogType.Moderation,
            CallFixture.At,
            new DiscordMessageBuilder().WithContent("saved")
        );

        (await this.Run((_, _) => Eff<GrimoireRuntime, Answer>.Pure(_answer.Logged(log))))
            .ShouldSucceed()
            .ShouldBe(CommandOutcome.Success);

        this._env.Alerts.Sent.ShouldHaveSingleItem()
            .Message.ShouldBe("Interaction probe: the guild log post failed: full");
    }

    [Fact]
    public async Task AnOutage_IsAlertedAsUnreachable_AndAnsweredGenerically()
    {
        (await this.Run((_, _) => Eff<GrimoireRuntime, Answer>.Fail(new Unavailable("down"))))
            .ShouldSucceed()
            .ShouldBe(CommandOutcome.Unavailable);

        this._env.Alerts.Sent.ShouldHaveSingleItem()
            .Message.ShouldBe(
                $"Interaction probe could not reach a dependency [Id `{FakeTelemetry.Id}`]: down"
            );
        this._io.Refusals.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task AFailedRefusal_IsOnlyLogged()
    {
        this._io.RefuseFails = Error.New("gone");

        (await this.Run(Answers, DiscordPermissions.None))
            .ShouldSucceed()
            .ShouldBe(CommandOutcome.Forbidden);

        this._env.Log.Entries.ShouldContain(entry =>
            entry.Template == "Could not send the error reply for interaction {Route}: {Reason}"
        );
    }

    [Fact]
    public async Task ALoggedAnswer_IsPostedAfterItIsSent()
    {
        var log = new GuildLogMessage(
            CallFixture.Guild,
            GuildLogType.Moderation,
            CallFixture.At,
            new DiscordMessageBuilder().WithContent("saved")
        );

        (
            await this.Run((_, _) => Eff<GrimoireRuntime, Answer>.Pure(_answer.Logged(log)))
        ).ShouldSucceed();

        this._env.GuildLog.Sent.ShouldBe([log]);
        var entries = this._env.Journal.Entries.ToList();
        entries.IndexOf("answer").ShouldBeLessThan(entries.IndexOf("guild log"));
        entries.IndexOf("answer").ShouldBeGreaterThanOrEqualTo(0);
    }

    [Theory]
    [InlineData(DiscordPermission.ManageGuild, "Manage Server")]
    [InlineData(DiscordPermission.ManageChannels, "Manage Channels")]
    [InlineData(DiscordPermission.Administrator, "Administrator")]
    public void ARefusal_NamesThePermissionAsDiscordDoes(
        DiscordPermission permission,
        string name
    ) =>
        InteractionBoundary<GrimoireRuntime>
            .MissingPermission(permission)
            .Message.ShouldBe($"You need the {name} permission to do this.");
}
