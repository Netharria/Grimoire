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
using static Grimoire.UnitTests.Features.Moderation.ModerationFixture;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Functional.Discord;

/// <summary><c>Effect.OrNone</c> and the member lookup built on it: only NotFound means "isn't there".</summary>
public sealed class FindMemberTests
{
    private readonly TestEnv _env = new();

    [Fact]
    public async Task AMember_IsSome()
    {
        this._env.Discord.Has(Member(Target, 10));

        (await this._env.Run(Discord<GrimoireRuntime>.FindMember(Guild, Target)))
            .ShouldSucceed()
            .ShouldBeSome()
            .User.Id.ShouldBe(Target);
    }

    [Fact]
    public async Task SomeoneNotInTheServer_IsNone() =>
        (await this._env.Run(Discord<GrimoireRuntime>.FindMember(Guild, Target)))
            .ShouldSucceed()
            .IsNone.ShouldBeTrue();

    /// <summary>An outage never passes for an absence.</summary>
    [Fact]
    public async Task AnOutage_StillFails()
    {
        this._env.Discord.Fails("Discord.GetMember", FakeDiscord.Outage("Discord.GetMember"));

        (await this._env.Run(Discord<GrimoireRuntime>.FindMember(Guild, Target)))
            .ShouldFail()
            .ShouldBeOfType<Unavailable>();
    }

    [Fact]
    public async Task OrNone_KeepsAnyOtherFailure()
    {
        var refused = new Forbidden("no");

        (await this._env.Run(Effect.OrNone(Eff<GrimoireRuntime, int>.Fail(refused))))
            .ShouldFail()
            .ShouldBe(refused);
    }
}
