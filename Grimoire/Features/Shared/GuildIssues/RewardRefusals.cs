// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Discord;

namespace Grimoire.Features.Shared.GuildIssues;

/// <summary>Why the bot can't give a role. Pure.</summary>
public static class RewardRefusals
{
    /// <summary>In <see cref="RewardRefusal" />'s order; <c>Unknown</c> when none holds now.</summary>
    [Pure]
    public static RewardRefusal Of(MemberSnapshot bot, RoleSnapshot role) =>
        role.Id.Value == role.Guild.Value
            ? RewardRefusal.Everyone
            : !bot.Permissions.HasPermission(DiscordPermission.Administrator)
              && !bot.Permissions.HasPermission(DiscordPermission.ManageRoles)
                ? RewardRefusal.NoManageRoles
                : role.IsManaged
                    ? RewardRefusal.Managed
                    : !BotRank.CanGive(bot, role)
                        ? RewardRefusal.AtOrAboveBot
                        : RewardRefusal.Unknown;
}

/// <summary>Why Discord refuses the bot a role. Checked in this order.</summary>
public enum RewardRefusal
{
    /// <summary>The role is @everyone, which every member already has.</summary>
    Everyone,
    NoManageRoles,
    Managed,
    AtOrAboveBot,

    /// <summary>None of the reasons holds now: something changed after the refusal.</summary>
    Unknown
}
