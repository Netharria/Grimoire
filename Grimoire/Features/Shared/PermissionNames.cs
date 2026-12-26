// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Text.RegularExpressions;
using LanguageExt;

namespace Grimoire.Features.Shared;

/// <summary>Permissions by the names Discord's settings show. Pure.</summary>
public static class PermissionNames
{
    /// <summary>
    ///     A permission's name as Discord's settings show it: "Manage Roles", "Send Messages in Threads". The names a
    ///     lock can report are spelled out; any other enum name is split into words.
    /// </summary>
    [Pure]
    public static string Of(DiscordPermission permission) =>
        permission switch
        {
            DiscordPermission.ViewChannel => "View Channel",
            DiscordPermission.ManageRoles => "Manage Roles",
            DiscordPermission.ManageMessages => "Manage Messages",
            DiscordPermission.SendMessages => "Send Messages",
            DiscordPermission.SendThreadMessages => "Send Messages in Threads",
            DiscordPermission.SendTtsMessages => "Send Text-to-Speech Messages",
            DiscordPermission.AddReactions => "Add Reactions",
            DiscordPermission.Connect => "Connect",
            DiscordPermission.Speak => "Speak",
            _ => Regex.Replace(permission.ToString(), "(?<=[a-z])(?=[A-Z])", " "),
        };

    /// <summary>
    ///     A permission's name as a channel's or category's permission settings show it: Manage Roles is "Manage
    ///     Permissions" there.
    /// </summary>
    [Pure]
    public static string InChannel(DiscordPermission permission) =>
        permission is DiscordPermission.ManageRoles ? "Manage Permissions" : Of(permission);

    /// <summary>Each permission set in <paramref name="permissions" />, in Discord's order.</summary>
    [Pure]
    public static Seq<DiscordPermission> In(DiscordPermissions permissions) =>
        toSeq(Enum.GetValues<DiscordPermission>()).Filter(permissions.HasPermission);
}
