// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using DSharpPlus.Entities;
using Grimoire.Features.Shared;
using Grimoire.Functional.Discord;
using Grimoire.Structs;
using static Grimoire.UnitTests.Functional.Fakes.CallFixture;

namespace Grimoire.UnitTests.Features.Shared;

/// <summary>Whether the invoker could give a role by hand: the owner always, anyone else with the permission and rank.</summary>
public sealed class InvokerRankTests
{
    private static readonly RoleId _role = new(70);

    private static RoleSnapshot RoleAt(int position) =>
        new(_role, Guild, "role", position, DiscordPermissions.None, false);

    private static MemberSnapshot Holding(DiscordPermission permission) =>
        TheModerator with
        {
            Permissions = new DiscordPermissions(permission),
        };

    private static string Refusal(MemberSnapshot invoker, int position) =>
        InvokerRank.CanGive(Acting(invoker), RoleAt(position)).ShouldFail().Message;

    [Fact]
    public void TheOwner_MayChooseARoleAboveTheirRoles() =>
        InvokerRank
            .CanGive(Acting(Member(Owner, 5)), RoleAt(40))
            .ShouldSucceed()
            .ShouldBe(RoleAt(40));

    [Fact]
    public void ManageServerOnly_IsRefused() =>
        Refusal(Holding(DiscordPermission.ManageGuild), 10)
            .ShouldBe(
                $"You need **Manage Roles** to choose a role I give out, such as <@&{_role}>."
            );

    [Theory]
    [InlineData(DiscordPermission.ManageRoles)]
    [InlineData(DiscordPermission.Administrator)]
    public void ARoleBelowTheirHighest_IsAllowed(DiscordPermission permission) =>
        InvokerRank
            .CanGive(Acting(Holding(permission)), RoleAt(19))
            .ShouldSucceed()
            .ShouldBe(RoleAt(19));

    [Theory]
    [InlineData(DiscordPermission.ManageRoles, 20)]
    [InlineData(DiscordPermission.ManageRoles, 21)]
    [InlineData(DiscordPermission.Administrator, 20)]
    [InlineData(DiscordPermission.Administrator, 21)]
    public void ARoleAtOrAboveTheirHighest_IsRefused(DiscordPermission permission, int position) =>
        Refusal(Holding(permission), position)
            .ShouldBe($"<@&{_role}> is at or above your highest role, so you can't choose it.");
}
