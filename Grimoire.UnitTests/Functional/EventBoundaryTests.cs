// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Runtime;
using Grimoire.Functional.Telemetry;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;
using Microsoft.Extensions.Logging;
using Unit = LanguageExt.Unit;

namespace Grimoire.UnitTests.Functional;

/// <summary>The event boundary, one test per case.</summary>
public sealed class EventBoundaryTests
{
    private static readonly GuildId _guild = new(10);
    private readonly TestEnv _env = new();

    private Task<Fin<CommandOutcome>> Run(Eff<GrimoireRuntime, Unit> effect) =>
        this._env.Run(EventBoundary<GrimoireRuntime>.Run("ProbeHandler", _guild, effect));

    private static Eff<GrimoireRuntime, Unit> Failing(Error error) =>
        Eff<GrimoireRuntime, Unit>.Fail(error);

    [Fact]
    public async Task Success_ReportsNothing()
    {
        (await this.Run(Eff<GrimoireRuntime, Unit>.Pure(unit)))
            .ShouldSucceed()
            .ShouldBe(CommandOutcome.Success);

        this._env.Alerts.Sent.ShouldBeEmpty();
        this._env.Log.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task NotFound_IsADebugLine_WithNoAlert()
    {
        (await this.Run(Failing(new NotFound("message deleted"))))
            .ShouldSucceed()
            .ShouldBe(CommandOutcome.NotFound);

        this._env.Alerts.Sent.ShouldBeEmpty();
        this._env.Log.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Debug);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InvalidAndForbidden_AreWarnings(bool invalid)
    {
        Error error = invalid ? new Invalid("too long") : new Forbidden("missing Manage Roles");

        await this.Run(Failing(error));

        var alert = this._env.Alerts.Sent.ShouldHaveSingleItem();
        alert.Severity.ShouldBe(AlertSeverity.Warning);
        alert.Type.ShouldBe(AlertType.EventHandlerFailure);
        alert.Discriminator.ShouldBe("ProbeHandler");
        alert.Guild.ShouldBe(Some(_guild));
        this._env.Log.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Warning);
    }

    [Fact]
    public async Task AnOutage_IsAnImmediateAlert()
    {
        await this.Run(Failing(Unavailable.From("db down", new TimeoutException())));

        var alert = this._env.Alerts.Sent.ShouldHaveSingleItem();
        alert.Severity.ShouldBe(AlertSeverity.Urgent);
        alert.Type.ShouldBe(AlertType.Unavailable);
        alert.Exception.ShouldBeSome().ShouldBeOfType<TimeoutException>();
        this._env.Log.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Error);
    }

    [Fact]
    public async Task AThrow_IsADefect_AndTheBoundaryStillSucceeds()
    {
        var outcome = await this.Run(
            Eff<GrimoireRuntime, Unit>.Lift(() => throw new InvalidOperationException("bug"))
        );

        outcome.ShouldSucceed().ShouldBe(CommandOutcome.Defect);
        var alert = this._env.Alerts.Sent.ShouldHaveSingleItem();
        alert.Type.ShouldBe(AlertType.UnhandledException);
        alert.Severity.ShouldBe(AlertSeverity.Urgent);
    }

    [Fact]
    public async Task AThrowWhileBuildingTheEffect_IsADefect()
    {
        var outcome = await this._env.Run(
            EventBoundary<GrimoireRuntime>.Run(
                "ProbeHandler",
                _guild,
                Eff<GrimoireRuntime, Unit>
                    .Pure(unit)
                    .Bind(
                        Eff<GrimoireRuntime, Unit> (_) =>
                            throw new InvariantViolationException("bad args")
                    )
            )
        );

        outcome.ShouldSucceed().ShouldBe(CommandOutcome.Defect);
    }
}

/// <summary>A handler made of steps: each failed step is reported by its name.</summary>
public sealed class EventBoundaryStepsTests
{
    private static readonly GuildId _guild = new(10);
    private readonly TestEnv _env = new();

    private Task<Fin<CommandOutcome>> Run(params StepFailure[] failures) =>
        this._env.Run(
            EventBoundary<GrimoireRuntime>.RunSteps(
                "ProbeHandler",
                _guild,
                Eff<GrimoireRuntime, Seq<StepFailure>>.Pure(toSeq(failures))
            )
        );

    [Fact]
    public async Task NoFailures_IsASuccess_WithNothingReported()
    {
        (await this.Run()).ShouldSucceed().ShouldBe(CommandOutcome.Success);

        this._env.Alerts.Sent.ShouldBeEmpty();
        this._env.Log.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task EachFailedStep_IsAlertedByItsName_AndTheWorstIsTheOutcome()
    {
        var outcome = await this.Run(
            new StepFailure("xp", new Forbidden("no Manage Roles")),
            new StepFailure("message_log", Unavailable.From("db down", new TimeoutException()))
        );

        outcome.ShouldSucceed().ShouldBe(CommandOutcome.Unavailable);
        this._env.Alerts.Sent.Map(alert => (alert.Discriminator, alert.Severity))
            .ShouldBe([
                ("ProbeHandler.xp", AlertSeverity.Warning),
                ("ProbeHandler.message_log", AlertSeverity.Urgent),
            ]);
        var span = this._env.Telemetry.Single("event ProbeHandler");
        span.Outcome.ShouldBe(nameof(CommandOutcome.Unavailable));
        span.Events.Map(@event => @event.Tags.Find(TelemetryNames.Step))
            .ShouldBe([Some((object)"xp"), Some((object)"message_log")]);
        this._env.Telemetry.Counts.Count(count => count.Counter == Counter.StepFailures)
            .ShouldBe(2);
    }

    [Fact]
    public async Task ANotFoundStep_IsADebugLine_WithNoAlert()
    {
        (await this.Run(new StepFailure("xp", new NotFound("gone"))))
            .ShouldSucceed()
            .ShouldBe(CommandOutcome.NotFound);

        this._env.Alerts.Sent.ShouldBeEmpty();
        this._env.Log.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Debug);
    }

    [Fact]
    public async Task AThrowingStep_IsADefect()
    {
        (await this.Run(new StepFailure("xp", Error.New(new InvalidOperationException("bug")))))
            .ShouldSucceed()
            .ShouldBe(CommandOutcome.Defect);

        this._env.Alerts.Sent.ShouldHaveSingleItem().Severity.ShouldBe(AlertSeverity.Urgent);
    }

    [Fact]
    public async Task AFailureOfTheWhole_IsReportedUnderTheHandler()
    {
        await this._env.Run(
            EventBoundary<GrimoireRuntime>.RunSteps(
                "ProbeHandler",
                _guild,
                Eff<GrimoireRuntime, Seq<StepFailure>>.Fail(new Unavailable("settings down"))
            )
        );

        this._env.Alerts.Sent.ShouldHaveSingleItem().Discriminator.ShouldBe("ProbeHandler");
    }
}
