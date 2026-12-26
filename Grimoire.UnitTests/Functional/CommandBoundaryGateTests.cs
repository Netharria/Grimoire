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

/// <summary>The runner's module gate, <c>[ModuleGate]</c>.</summary>
public sealed class CommandBoundaryGateTests
{
    private static readonly GuildId _guild = new(10);

    private static readonly Reply _done = Reply.Of(GrimoireColor.Purple, "done");

    private readonly TestEnv _env = new();

    public CommandBoundaryGateTests()
    {
        this._env.ThreadLocks.Has(_guild);
    }

    private bool _acted;
    private bool _validated;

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

    private Task<Fin<CommandOutcome>> Run(
        Invocation invocation,
        Option<Module> gate,
        Privacy? privacy = null
    ) =>
        this._env.Run(
            CommandBoundary<CommandRuntime>.Run(
                invocation,
                Eff<CommandRuntime, Privacy>.Pure(privacy ?? Privacy.Public),
                _ =>
                {
                    this._validated = true;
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
    public async Task AModuleThatIsOn_LetsTheCommandRun()
    {
        this._env.Settings.Has(_guild, new ModuleStates { Leveling = true });

        (await this.Run(Slash, Module.Leveling)).ShouldSucceed().ShouldBe(CommandOutcome.Success);

        this._acted.ShouldBeTrue();
        this._env.Journal.Entries.ShouldBe([
            "index Enforces",
            "settings.read Modules",
            "deferred",
            "replied",
        ]);
    }

    [Fact]
    public async Task AModuleThatIsOff_IsRefusedBeforeValidationAndTheDefer_InRed()
    {
        (await this.Run(Slash, Module.Leveling)).ShouldSucceed().ShouldBe(CommandOutcome.Forbidden);

        var refused = this._env.Command.Calls.ShouldHaveSingleItem().ShouldBeOfType<Refused>();
        refused.Delivery.ShouldBe(Delivery.Ephemeral);
        refused.Embed.Description.ShouldBe("This module is disabled in this server.");
        refused.Embed.Color.ShouldBe(GrimoireColor.Red);
        this._validated.ShouldBeFalse();
        this._acted.ShouldBeFalse();
        this._env.Journal.Entries.ShouldBe(["index Enforces", "settings.read Modules", "refused"]);
        this._env.Alerts.Sent.ShouldBeEmpty();
        this._env.GuildIssues.Reported.ShouldBeEmpty();
    }

    [Fact]
    public async Task AFailedLookup_IsAnOutage_TheGenericReplyAfterAnUrgentAlert()
    {
        this._env.Settings.Fails(new Unavailable("settings down"));

        (await this.Run(Slash, Module.Moderation))
            .ShouldSucceed()
            .ShouldBe(CommandOutcome.Unavailable);

        this._env.Alerts.Sent.ShouldHaveSingleItem().Severity.ShouldBe(AlertSeverity.Urgent);
        this._env.Command.Calls.ShouldHaveSingleItem()
            .ShouldBeOfType<Refused>()
            .Embed.Description!.ShouldContain(FakeTelemetry.Id);
        this._env.Journal.Entries.ShouldBe([
            "index Enforces",
            "settings.read Modules",
            "alert Unavailable",
            "refused",
        ]);
        this._acted.ShouldBeFalse();
    }

    [Fact]
    public async Task NoGate_ReadsNoSettings()
    {
        await this.Run(Slash, None);

        this._env.Journal.Entries.ShouldNotContain(entry =>
            entry.StartsWith("settings", StringComparison.Ordinal)
        );
        this._acted.ShouldBeTrue();
    }

    [Fact]
    public async Task General_IsAlwaysOn_WithoutARead()
    {
        await this.Run(Slash, Module.General);

        this._env.Journal.Entries.ShouldBe(["index Enforces", "deferred", "replied"]);
    }

    [Fact]
    public async Task APrivateCommandRunAsText_ReactsWithoutReadingTheGate()
    {
        var outcome = await this.Run(
            Slash with
            {
                Kind = InvocationKind.Text,
            },
            Module.Leveling,
            Privacy.Private
        );

        outcome.ShouldSucceed().ShouldBe(CommandOutcome.PrivateOnText);
        this._env.Journal.Entries.ShouldBe(["index Enforces", "reacted"]);
    }

    [Fact]
    public async Task AGatedCommandOutsideAGuild_IsADefect()
    {
        (await this.Run(Slash with { Guild = None }, Module.Leveling))
            .ShouldSucceed()
            .ShouldBe(CommandOutcome.Defect);

        this._acted.ShouldBeFalse();
    }

    [Fact]
    public async Task TheGatesRead_OpensNoSpanOfItsOwn()
    {
        this._env.Settings.Has(_guild, new ModuleStates { Leveling = true });

        await this.Run(Slash, Module.Leveling);

        this._env.Telemetry.Spans.ShouldNotContain(span => span.Name == "settings Modules.Read");
    }
}
