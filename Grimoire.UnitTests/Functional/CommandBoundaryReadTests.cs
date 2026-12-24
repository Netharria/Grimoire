// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Shared.Alerts;
using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Runtime;
using Grimoire.Settings.Domain.Documents;
using Grimoire.Structs;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using static Grimoire.UnitTests.Functional.Fakes.CommandCall;

namespace Grimoire.UnitTests.Functional;

/// <summary>A command's reads: after the module gate, before validation and the defer.</summary>
public sealed class CommandBoundaryReadTests
{
    private static readonly GuildId _guild = new(10);
    private static readonly Reply _done = Reply.Of(GrimoireColor.Purple, "done");

    private readonly TestEnv _env = new();

    public CommandBoundaryReadTests()
    {
        this._env.ThreadLocks.Has(_guild);
    }

    private bool _acted;
    private Option<string> _validatedWith;

    private static Invocation Slash { get; } =
        new(
            "Probe",
            InvocationKind.Slash,
            _guild,
            new ChannelId(20),
            new UserId(30),
            DiscordPermissions.None,
            TestEnv.Start
        );

    private Eff<CommandRuntime, string> Reads(Fin<string> answer) =>
        Eff<CommandRuntime, string>.Lift(() =>
        {
            this._env.Journal.Add("read");
            return answer;
        });

    private Task<Fin<CommandOutcome>> Run(
        Eff<CommandRuntime, string> read,
        Option<Module> gate = default,
        Invocation? invocation = null
    ) =>
        this._env.Run(
            CommandBoundary<CommandRuntime>.Run(
                invocation ?? Slash,
                Eff<CommandRuntime, Privacy>.Pure(Privacy.Public),
                _ => read,
                (_, value) =>
                {
                    this._validatedWith = value;
                    return Success<Error, int>(1);
                },
                _ =>
                    Eff<CommandRuntime, Reply>.Lift(() =>
                    {
                        this._acted = true;
                        return _done;
                    }),
                gate
            )
        );

    [Fact]
    public async Task TheReadsValue_GoesToValidation_BeforeTheDefer()
    {
        (await this.Run(this.Reads("acting"))).ShouldSucceed().ShouldBe(CommandOutcome.Success);

        this._validatedWith.ShouldBe(Some("acting"));
        this._acted.ShouldBeTrue();
        this._env.Journal.Entries.ShouldBe(["index Enforces", "read", "deferred", "replied"]);
    }

    [Fact]
    public async Task AGatedCommand_ReadsAfterTheGate()
    {
        this._env.Settings.Has(_guild, new ModuleStates { Moderation = true });

        await this.Run(this.Reads("acting"), Module.Moderation);

        this._env.Journal.Entries.ShouldBe([
            "index Enforces",
            "settings.read Modules",
            "read",
            "deferred",
            "replied",
        ]);
    }

    [Fact]
    public async Task AModuleThatIsOff_ReadsNothing()
    {
        (await this.Run(this.Reads("acting"), Module.Moderation))
            .ShouldSucceed()
            .ShouldBe(CommandOutcome.Forbidden);

        this._env.Journal.Entries.ShouldBe(["index Enforces", "settings.read Modules", "refused"]);
        this._validatedWith.ShouldBe(None);
    }

    [Fact]
    public async Task APrivateCommandRunAsText_ReadsNothing()
    {
        await this._env.Run(
            CommandBoundary<CommandRuntime>.Run(
                Slash with
                {
                    Kind = InvocationKind.Text,
                },
                Eff<CommandRuntime, Privacy>.Pure(Privacy.Private),
                _ => this.Reads("acting"),
                (_, _) => Success<Error, int>(1),
                _ => Eff<CommandRuntime, Reply>.Pure(_done)
            )
        );

        this._env.Journal.Entries.ShouldNotContain("read");
    }

    [Fact]
    public async Task AnOutage_IsTheGenericReplyAfterAnUrgentAlert_WithoutValidationOrADefer()
    {
        var outcome = await this.Run(this.Reads(new Unavailable("Discord could not be reached.")));

        outcome.ShouldSucceed().ShouldBe(CommandOutcome.Unavailable);
        var alert = this._env.Alerts.Sent.ShouldHaveSingleItem();
        alert.Severity.ShouldBe(AlertSeverity.Urgent);
        alert.Type.ShouldBe(AlertType.Unavailable);
        this._env.Command.Calls.ShouldHaveSingleItem()
            .ShouldBeOfType<Refused>()
            .Embed.Description.ShouldBe(Replies.Generic("Probe", FakeTelemetry.Id).Description);
        this._env.Journal.Entries.ShouldBe([
            "index Enforces",
            "read",
            "alert Unavailable",
            "refused",
        ]);
        this._validatedWith.ShouldBe(None);
        this._acted.ShouldBeFalse();
    }

    [Fact]
    public async Task NotFound_IsARefusal_EphemeralOnSlash()
    {
        var outcome = await this.Run(this.Reads(new NotFound("You're no longer in this server.")));

        outcome.ShouldSucceed().ShouldBe(CommandOutcome.NotFound);
        var refused = this._env.Command.Calls.ShouldHaveSingleItem().ShouldBeOfType<Refused>();
        refused.Delivery.ShouldBe(Delivery.Ephemeral);
        refused.Embed.Description.ShouldBe("You're no longer in this server.");
        this._env.Alerts.Sent.ShouldBeEmpty();
    }

    [Fact]
    public async Task NotFound_IsAPublicRefusal_OnText()
    {
        await this.Run(
            this.Reads(new NotFound("You're no longer in this server.")),
            invocation: Slash with
            {
                Kind = InvocationKind.Text,
            }
        );

        this._env.Command.Calls.ShouldHaveSingleItem()
            .ShouldBeOfType<Refused>()
            .Delivery.ShouldBe(Delivery.Public);
    }

    [Fact]
    public async Task AThrowingRead_IsADefect()
    {
        var outcome = await this.Run(
            Eff<CommandRuntime, Unit>
                .Pure(unit)
#pragma warning disable CA2201
                .Map(string (_) => throw new NullReferenceException("no member"))
#pragma warning restore CA2201
        );

        outcome.ShouldSucceed().ShouldBe(CommandOutcome.Defect);
        this._env.Alerts.Sent.ShouldHaveSingleItem().Type.ShouldBe(AlertType.UnhandledException);
        this._validatedWith.ShouldBe(None);
    }

    [Fact]
    public async Task ABuildOfTheReadThatThrows_IsADefect()
    {
        var outcome = await this._env.Run(
            CommandBoundary<CommandRuntime>.Run(
                Slash,
                Eff<CommandRuntime, Privacy>.Pure(Privacy.Public),
                Eff<CommandRuntime, string> (_) =>
                    throw new InvalidOperationException("built badly"),
                (_, _) => Success<Error, int>(1),
                _ => Eff<CommandRuntime, Reply>.Pure(_done)
            )
        );

        outcome.ShouldSucceed().ShouldBe(CommandOutcome.Defect);
    }
}
