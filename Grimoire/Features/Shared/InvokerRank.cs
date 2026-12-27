// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using LanguageExt;

namespace Grimoire.Features.Shared;

/// <summary>Whether the invoker could give a role by hand, as Discord decides it. Pure.</summary>
public static class InvokerRank
{
    /// <summary>
    ///     The role, when the invoker owns the server, or holds Manage Roles or Administrator and the role is below
    ///     their highest role.
    /// </summary>
    [Pure]
    public static Validation<Error, RoleSnapshot> CanGive(ActingMembers acting, RoleSnapshot role)
    {
        if (acting.Invoker.User.Id == acting.Owner)
            return Success<Error, RoleSnapshot>(role);

        if (!ManagesRoles(acting.Invoker))
            return new Forbidden(
                $"You need **Manage Roles** to choose a role I give out, such as {MentionText.Of(role.Id)}."
            );

        if (role.Position >= acting.Invoker.TopRolePosition)
            return new Forbidden(
                $"{MentionText.Of(role.Id)} is at or above your highest role, so you can't choose it."
            );

        return Success<Error, RoleSnapshot>(role);
    }

    /// <summary>Whether the member holds Manage Roles or Administrator.</summary>
    [Pure]
    private static bool ManagesRoles(MemberSnapshot member) =>
        member.Permissions.HasPermission(DiscordPermission.Administrator)
        || member.Permissions.HasPermission(DiscordPermission.ManageRoles);
}
