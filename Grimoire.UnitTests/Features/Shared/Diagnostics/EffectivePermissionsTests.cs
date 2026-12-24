// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Shared;
using Grimoire.Functional.Discord;
using static Grimoire.UnitTests.Features.Moderation.Diagnostics.DiagnosticsTestData;

namespace Grimoire.UnitTests.Features.Shared.Diagnostics;

public sealed class EffectivePermissionsTests
{
    private static readonly DiscordPermissions _everyoneBase = See | Speak;

    private static DiscordPermissions For(ChannelLayout channel, params RoleId[] held) =>
        EffectivePermissions.In(channel, TestGuild, _everyoneBase, toSeq(held), None);

    private static DiscordPermissions ForMember(ChannelLayout channel, ulong member) =>
        EffectivePermissions.In(
            channel,
            TestGuild,
            _everyoneBase,
            [ModeratorRole],
            Some(new UserId(member))
        );

    [Fact]
    public void Everyone_base_permissions_apply_without_overwrites() =>
        For(Channel()).HasAllPermissions(Speak).ShouldBeTrue();

    [Fact]
    public void Everyone_overwrite_deny_removes_permissions() =>
        For(Channel(overwrites: Role(Everyone, deny: Speak)))
            .HasAnyPermission(Speak)
            .ShouldBeFalse();

    [Fact]
    public void Role_overwrite_deny_removes_permissions_from_holders_only()
    {
        var channel = Channel(overwrites: Role(MuteRole, deny: Speak));

        For(channel, MuteRole).HasAnyPermission(Speak).ShouldBeFalse();
        For(channel).HasAllPermissions(Speak).ShouldBeTrue();
    }

    [Fact]
    public void A_role_allow_beats_another_roles_deny() =>
        For(Channel(overwrites: [MuteDeny, Role(ModeratorRole, Speak)]), MuteRole, ModeratorRole)
            .HasAllPermissions(Speak)
            .ShouldBeTrue();

    [Fact]
    public void Administrator_in_the_base_bypasses_overwrites() =>
        EffectivePermissions
            .In(
                Channel(overwrites: Role(Everyone, deny: See | Speak)),
                TestGuild,
                Only(DiscordPermission.Administrator),
                [],
                None
            )
            .ShouldBe(DiscordPermissions.All);

    /// <remarks>Without View Channel, Discord grants nothing else in the channel.</remarks>
    [Fact]
    public void A_channel_the_member_cannot_see_grants_nothing() =>
        For(Channel(overwrites: Role(Everyone, deny: See))).ShouldBe(DiscordPermissions.None);

    [Fact]
    public void A_role_that_may_see_a_hidden_channel_gets_its_permissions() =>
        For(
                Channel(overwrites: [Role(Everyone, deny: See), Role(ModeratorRole, See)]),
                ModeratorRole
            )
            .HasAllPermissions(Speak)
            .ShouldBeTrue();

    [Fact]
    public void Overwrites_for_roles_the_member_does_not_hold_are_ignored() =>
        For(Channel(overwrites: Role(ModeratorRole, deny: Speak)))
            .HasAllPermissions(Speak)
            .ShouldBeTrue();

    [Fact]
    public void The_members_own_overwrite_comes_last_and_beats_a_roles_deny() =>
        ForMember(Channel(overwrites: [Role(ModeratorRole, deny: Speak), Member(999, Speak)]), 999)
            .HasAllPermissions(Speak)
            .ShouldBeTrue();

    [Fact]
    public void The_members_own_deny_of_view_channel_hides_the_channel() =>
        ForMember(Channel(overwrites: Member(999, DiscordPermissions.None, See)), 999)
            .ShouldBe(DiscordPermissions.None);

    [Fact]
    public void Another_members_overwrite_is_ignored() =>
        ForMember(Channel(overwrites: Member(888, DiscordPermissions.None, Speak)), 999)
            .HasAllPermissions(Speak)
            .ShouldBeTrue();
}
