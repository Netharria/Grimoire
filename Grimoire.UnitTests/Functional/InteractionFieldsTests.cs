// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Functional.Boundary;

namespace Grimoire.UnitTests.Functional;

/// <summary>What the interaction runner reads from an interaction.</summary>
public sealed class InteractionFieldsTests
{
    [Fact]
    public void AMenusValues_AreSelected() =>
        InteractionFields.Selected(["a", "b"]).ShouldBe(["a", "b"]);

    [Fact]
    public void AButton_SelectsNothing() => InteractionFields.Selected(null).ShouldBeEmpty();

    [Fact]
    public void AModalsInputs_AreFieldsByCustomId_WithAMissingValueEmpty() =>
        InteractionFields
            .Fields([("name", "pepe"), ("text", null)])
            .ShouldBe(HashMap(("name", "pepe"), ("text", "")));

    [Fact]
    public void AnInteraction_IsASlashInvocationOfItsRoute()
    {
        var at = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

        var invocation = InteractionFields.Invocation(
            "editor:save",
            7,
            8,
            9,
            new DiscordPermissions(DiscordPermission.ManageGuild),
            at
        );

        invocation.ShouldBe(
            new Invocation(
                "interaction editor:save",
                InvocationKind.Slash,
                Some(new GuildId(7)),
                new ChannelId(8),
                new UserId(9),
                new DiscordPermissions(DiscordPermission.ManageGuild),
                at
            )
        );
    }

    [Fact]
    public void AnInteractionOutsideAGuild_HasNoGuildOrPermissions()
    {
        var invocation = InteractionFields.Invocation(
            "x",
            null,
            8,
            9,
            null,
            DateTimeOffset.UnixEpoch
        );

        invocation.Guild.IsNone.ShouldBeTrue();
        invocation.Permissions.ShouldBe(DiscordPermissions.None);
    }
}
