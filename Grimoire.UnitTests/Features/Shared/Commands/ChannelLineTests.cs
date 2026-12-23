// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Shared.Commands;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Runtime;
using Grimoire.UnitTests.Functional.Fakes;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Shared.Commands;

/// <summary>A channel setting as a view shows it: the mention, a deleted channel's id, or Off.</summary>
public sealed class ChannelLineTests
{
    private static readonly ChannelId _channel = new(70);
    private readonly TestEnv _env = new();

    [Fact]
    public async Task NoChannel_IsOff_WithoutALookup()
    {
        this._env.Discord.Fails("Discord.GetChannel", FakeDiscord.Outage());

        ChannelLine
            .Text(await this._env.Run(ChannelLine<GrimoireRuntime>.Of(null)).ShouldSucceed())
            .ShouldBe("Off");
    }

    [Fact]
    public async Task AChannelDiscordHas_IsItsMention()
    {
        this._env.Discord.Has(
            new ChannelSnapshot(_channel, Guild, "logs", DiscordChannelType.Text, None)
        );

        ChannelLine
            .Text(await this._env.Run(ChannelLine<GrimoireRuntime>.Of(_channel)).ShouldSucceed())
            .ShouldBe("<#70>");
    }

    [Fact]
    public async Task AChannelDiscordDoesNotHave_IsDeleted_WithItsId() =>
        ChannelLine
            .Text(await this._env.Run(ChannelLine<GrimoireRuntime>.Of(_channel)).ShouldSucceed())
            .ShouldBe("deleted channel (`70`)");

    [Fact]
    public async Task AnOutage_FailsTheView()
    {
        this._env.Discord.Fails("Discord.GetChannel", FakeDiscord.Outage());

        (await this._env.Run(ChannelLine<GrimoireRuntime>.Of(_channel)))
            .ShouldFail()
            .ShouldBeOfType<Unavailable>();
    }
}
