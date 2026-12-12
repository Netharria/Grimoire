// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Features.Moderation.Diagnostics;

/// <summary>
///     Discord's permission resolution order for a hypothetical member holding a given set of roles. The held roles'
///     overwrites are combined: every deny, then every allow, so an allow beats another role's deny. A member who can't
///     view the channel gets no permissions in it, so a hidden channel can't leak.
/// </summary>
public static class EffectivePermissions
{
    /// <param name="heldRoleIds">The member's roles, not counting @everyone which everyone has.</param>
    public static DiscordPermissions For(
        IReadOnlyList<RoleSnapshot> roles,
        ulong guildId,
        ChannelSnapshot channel,
        IReadOnlySet<ulong> heldRoleIds)
    {
        var basePermissions = roles
            .Where(role => role.Id == guildId || heldRoleIds.Contains(role.Id))
            .Aggregate(DiscordPermissions.None, (acc, role) => acc | role.Permissions);

        if (basePermissions.HasPermission(DiscordPermission.Administrator))
            return DiscordPermissions.All;

        var permissions = basePermissions;

        if (channel.Overwrites.FirstOrDefault(o => o is { Target: OverwriteTarget.Role } && o.Id == guildId)
            is { } everyone)
            permissions = (permissions & ~everyone.Denied) | everyone.Allowed;

        var held = channel.Overwrites
            .Where(o => o is { Target: OverwriteTarget.Role } && o.Id != guildId && heldRoleIds.Contains(o.Id))
            .ToList();
        var deny = held.Aggregate(DiscordPermissions.None, (acc, o) => acc | o.Denied);
        var allow = held.Aggregate(DiscordPermissions.None, (acc, o) => acc | o.Allowed);

        var resolved = (permissions & ~deny) | allow;

        return resolved.HasPermission(DiscordPermission.ViewChannel) ? resolved : DiscordPermissions.None;
    }
}
