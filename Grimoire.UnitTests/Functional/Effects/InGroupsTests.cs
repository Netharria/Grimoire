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

namespace Grimoire.UnitTests.Functional.Effects;

/// <summary><c>Effect.InGroups</c>: results in order, at most the width at once, and a failure by its case.</summary>
public sealed class InGroupsTests
{
    private readonly TestEnv _env = new();
    private int _running;
    private int _most;

    private Eff<GrimoireRuntime, int> Track(int item) =>
        liftEff<GrimoireRuntime, int>(async _ =>
        {
            this._most = Math.Max(this._most, Interlocked.Increment(ref this._running));
            await Task.Delay(20, TestContext.Current.CancellationToken);
            Interlocked.Decrement(ref this._running);
            return item * 10;
        });

    [Fact]
    public async Task Results_AreInTheItemsOrder() =>
        (await this._env.Run(Effect.InGroups(toSeq(Enumerable.Range(1, 7)), 3, this.Track)))
            .ShouldSucceed()
            .ShouldBe([10, 20, 30, 40, 50, 60, 70]);

    [Fact]
    public async Task AtMostTheWidth_RunAtOnce_AndMoreThanOne()
    {
        await this._env.Run(Effect.InGroups(toSeq(Enumerable.Range(1, 8)), 4, this.Track));

        this._most.ShouldBeInRange(2, 4);
    }

    [Fact]
    public async Task AFailure_FailsWithItsCase() =>
        (
            await this._env.Run(
                Effect.InGroups(Seq(1, 2, 3), 2, item =>
                    item == 2
                        ? Eff<GrimoireRuntime, int>.Fail(new Unavailable("down"))
                        : Eff<GrimoireRuntime, int>.Pure(item)
                )
            )
        )
            .ShouldFail()
            .ShouldBeOfType<Unavailable>()
            .Message.ShouldBe("down");

    [Fact]
    public async Task NoItems_IsEmpty() =>
        (
            await this._env.Run(
                Effect.InGroups(Seq<int>(), 4, item => Eff<GrimoireRuntime, int>.Pure(item))
            )
        )
            .ShouldSucceed()
            .ShouldBeEmpty();
}
