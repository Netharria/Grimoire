// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using JetBrains.Annotations;

namespace Grimoire.Domain;

/// <summary>The roles that may use a custom command, and the roles that never may.</summary>
/// <param name="Allow">When not empty, only members with one of these roles may use the command.</param>
/// <param name="Deny">Members with any of these roles may never use the command, whatever else they hold.</param>
public sealed record CommandAccess(
    LanguageExt.HashSet<RoleId> Allow,
    LanguageExt.HashSet<RoleId> Deny
)
{
    /// <summary>No allow roles and no deny roles.</summary>
    public static CommandAccess Everyone { get; } = new([], []);

    /// <summary>Whether the command has an allow list: only members with one of its roles may use it.</summary>
    public bool IsRestricted => !this.Allow.IsEmpty;

    /// <summary>No allow roles means everyone may; a deny role always wins.</summary>
    [Pure]
    public bool Allows(IEnumerable<RoleId> memberRoles)
    {
        var roles = toHashSet(memberRoles);
        return (this.Allow.IsEmpty || this.Allow.Exists(roles.Contains))
            && !this.Deny.Exists(roles.Contains);
    }
}
