// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Array = System.Array;

namespace Grimoire.UnitTests.Features.CustomCommands;

public sealed class CommandAccessTests
{
    private static readonly RoleId _allow = new(10UL),
        _deny = new(20UL),
        _unrelated = new(30UL);

    /// <summary>Every combination of the allow and deny lists against a member's roles.</summary>
    [Theory]
    [InlineData(false, false, false, false, true)]
    [InlineData(true, false, true, false, true)]
    [InlineData(true, false, false, false, false)]
    [InlineData(false, true, false, false, true)]
    [InlineData(false, true, false, true, false)]
    [InlineData(true, true, true, false, true)]
    [InlineData(true, true, true, true, false)]
    [InlineData(true, true, false, false, false)]
    [InlineData(true, true, false, true, false)]
    public void Allows_FollowsTheRolePolicy(
        bool allowConfigured,
        bool denyConfigured,
        bool hasAllowRole,
        bool hasDenyRole,
        bool expected
    )
    {
        RoleId[] memberRoles =
        [
            _unrelated,
            .. hasAllowRole ? [_allow] : Array.Empty<RoleId>(),
            .. hasDenyRole ? [_deny] : Array.Empty<RoleId>(),
        ];
        var access = new CommandAccess(
            allowConfigured ? [_allow] : [],
            denyConfigured ? [_deny] : []
        );

        access.Allows(memberRoles).ShouldBe(expected);
    }

    [Fact]
    public void Everyone_AllowsAMemberWithNoRoles() =>
        CommandAccess.Everyone.Allows([]).ShouldBeTrue();

    [Fact]
    public void ARoleInBothLists_IsDenied() =>
        new CommandAccess([_allow], [_allow]).Allows([_allow]).ShouldBeFalse();

    [Fact]
    public void AnyOneAllowRole_IsEnough() =>
        new CommandAccess([_allow, _unrelated], []).Allows([_unrelated]).ShouldBeTrue();

    [Fact]
    public void IsRestricted_OnlyWithAllowRoles()
    {
        new CommandAccess([_allow], []).IsRestricted.ShouldBeTrue();
        new CommandAccess([], [_deny]).IsRestricted.ShouldBeFalse();
    }
}
