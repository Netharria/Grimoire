// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;
using LanguageExt;

namespace Grimoire.Features.CustomCommands;

/// <summary>A member asking about the server's commands: their roles, and whether they manage the server.</summary>
public sealed record CommandViewer(Seq<RoleId> Roles, bool ManagesServer)
{
    /// <summary>A manager sees every command; anyone else only those whose roles let them use it. Pure.</summary>
    [Pure]
    public bool Sees(LearnedCommand command) =>
        this.ManagesServer || command.Access.Allows(this.Roles);

    /// <summary>The invoker, with Manage Server (or Administrator) from the invocation's permissions.</summary>
    [Pure]
    public static CommandViewer Of(Invocation invocation, MemberSnapshot member) =>
        new(
            member.Roles,
            invocation.Permissions.HasPermission(DiscordPermission.ManageGuild)
                || invocation.Permissions.HasPermission(DiscordPermission.Administrator)
        );
}
