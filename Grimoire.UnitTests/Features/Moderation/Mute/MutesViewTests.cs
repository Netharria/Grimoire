// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Moderation.Mute.Commands;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;
using static Grimoire.UnitTests.Features.Moderation.ModerationFixture;
using static Grimoire.UnitTests.Features.Moderation.Mute.MuteFixture;

namespace Grimoire.UnitTests.Features.Moderation.Mute;

/// <summary>/Mutes View marks the mutes that aren't on yet (spec 3.4, UX 7, OQ-6).</summary>
public sealed class MutesViewTests
{
    [Fact]
    public void AnAppliedMute_IsTheMention() =>
        MuteAdminCommands.Describe(AMute(new ItemState.Active(At), At.AddHours(1)), "<@40>").ShouldBe("<@40>");

    [Fact]
    public void AQueuedMute_SaysSo() =>
        MuteAdminCommands.Describe(AMute(new ItemState.Pending(), At.AddHours(1)), "<@40>").ShouldBe("<@40> (queued)");

    [Fact]
    public void AWaitingMute_SaysItWaitsForARejoin() =>
        MuteAdminCommands.Describe(AMute(new ItemState.Pending(), At.AddHours(1)), null)
            .ShouldBe("`40` (waiting for them to rejoin)");

    [Fact]
    public void AnActiveMuteOfSomeoneWhoLeft_SaysTheyLeft() =>
        MuteAdminCommands.Describe(AMute(new ItemState.Active(At), At.AddHours(1)), null)
            .ShouldBe("`40` (left the server)");
}
