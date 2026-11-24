// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Effects;
using Grimoire.Functional.Runtime;
using Grimoire.UnitTests.Functional.Fakes;
using LanguageExt;

namespace Grimoire.UnitTests.Functional;

/// <summary><c>Effect.When</c> and <c>Effect.Unless</c>: the guards a query step uses instead of a conditional.</summary>
public sealed class EffectGuardTests
{
    private readonly TestEnv _env = new();
    private int _runs;

    private Eff<GrimoireRuntime, LanguageExt.Unit> Counted =>
        Eff<GrimoireRuntime, LanguageExt.Unit>.Lift(() =>
        {
            this._runs++;
            return unit;
        });

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task When_RunsTheEffectOnlyIfTheConditionHolds(bool condition, int runs)
    {
        (await this._env.Run(Effect.When(condition, this.Counted))).ShouldSucceed();

        this._runs.ShouldBe(runs);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task Unless_RunsTheEffectOnlyIfTheConditionDoesNotHold(bool condition, int runs)
    {
        (await this._env.Run(Effect.Unless(condition, this.Counted))).ShouldSucceed();

        this._runs.ShouldBe(runs);
    }

    /// <summary>A guarded failure fails only when it runs.</summary>
    [Fact]
    public async Task AGuardedFailure_FailsOnlyWhenItRuns()
    {
        var failure = Eff<GrimoireRuntime, LanguageExt.Unit>.Fail(new Invalid("no"));

        (await this._env.Run(Effect.When(true, failure))).ShouldFail().ShouldBeOfType<Invalid>().Message.ShouldBe("no");
        (await this._env.Run(Effect.When(false, failure))).ShouldSucceed();
        (await this._env.Run(Effect.Unless(true, failure))).ShouldSucceed();
    }
}
