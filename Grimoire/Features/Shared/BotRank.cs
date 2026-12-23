// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Discord;

namespace Grimoire.Features.Shared;

/// <summary>What Discord lets the bot do by its rank. Pure.</summary>
public static class BotRank
{
    /// <summary>Discord refuses a role at or above the bot's highest role.</summary>
    [Pure]
    public static bool CanGive(ActingMembers acting, RoleSnapshot role) =>
        CanGive(acting.Bot, role);

    /// <summary>Discord refuses a role at or above the bot's highest role.</summary>
    [Pure]
    public static bool CanGive(MemberSnapshot bot, RoleSnapshot role) =>
        role.Position < bot.TopRolePosition;
}
