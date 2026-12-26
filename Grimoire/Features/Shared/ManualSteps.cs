// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.Features.Shared;

/// <summary>The by-hand steps the reports give, worded with where to click in Discord. Pure.</summary>
public static class ManualSteps
{
    /// <summary>
    ///     "in **Server Settings > Roles**, open **Grimoire** (my role), then **Permissions**, and turn on **Manage
    ///     Roles**".
    /// </summary>
    [Pure]
    public static string InServer(Seq<DiscordPermission> permissions, TextStyle style) =>
        InServer(Remedies.Names(permissions, style), style);

    /// <summary>"in **Server Settings > Roles**, open **Grimoire** (my role), then **Permissions**, and turn on <paramref name="what" />".</summary>
    [Pure]
    public static string InServer(string what, TextStyle style) =>
        $"in {style.Bold("Server Settings > Roles")}, open {style.MyRole}, then {style.Bold("Permissions")}, "
        + $"and turn on {what}";

    /// <summary>
    ///     "in #voice, open **Edit Channel > Permissions**, select **Grimoire** (my role), adding it with **+** if it
    ///     isn't listed, and set **Connect** and **Manage Permissions** to allow (**✓**)".
    /// </summary>
    [Pure]
    public static string Grant(string where, Seq<DiscordPermission> permissions, TextStyle style) =>
        Grant(where, NamesInChannel(permissions, style), style);

    /// <summary>The bot's role set to allow <paramref name="what" /> in <paramref name="where" />.</summary>
    [Pure]
    public static string Grant(string where, string what, TextStyle style) =>
        $"in {where}, open {style.Bold("Edit Channel > Permissions")}, select {style.MyRole}, adding it with "
        + $"{style.Bold("+")} if it isn't listed, and set {what} to allow ({style.Bold("✓")})";

    /// <summary>
    ///     "in each channel listed, open **Edit Channel > Permissions**, select each role named, and set each permission
    ///     named to neutral (**/**)".
    /// </summary>
    [Pure]
    public static string Clear(string where, string who, TextStyle style) =>
        $"in {where}, open {style.Bold("Edit Channel > Permissions")}, select {who}, and set each permission named "
        + $"to neutral ({style.Bold("/")})";

    /// <summary>"in **Server Settings > Roles**, drag **Grimoire** (my role) above <paramref name="above" />".</summary>
    [Pure]
    public static string RoleOrder(string above, TextStyle style) =>
        $"in {style.Bold("Server Settings > Roles")}, drag {style.MyRole} above {above}";

    /// <summary>"**Connect** and **Manage Permissions**": the permissions as a channel's settings name them.</summary>
    [Pure]
    public static string NamesInChannel(Seq<DiscordPermission> permissions, TextStyle style) =>
        Remedies.And(
            permissions.Map(permission => style.Bold(PermissionNames.InChannel(permission)))
        );

    /// <summary>
    ///     A list item per channel, an item under it per role or member, and an item under that per permission, named
    ///     as a channel's settings name it.
    /// </summary>
    [Pure]
    public static string Nested(Seq<NestedChannel> channels) =>
        string.Concat(
            channels.Map(channel =>
                $"- {channel.Channel}\n" + string.Concat(channel.Targets.Map(Target))
            )
        );

    [Pure]
    private static string Target(NestedTarget target) =>
        $"  - {target.Name}\n"
        + string.Concat(
            target.Permissions.Map(permission => $"    - {PermissionNames.InChannel(permission)}\n")
        );
}

/// <summary>A channel in a by-hand list, as the report names it, with the roles or members to change there.</summary>
public sealed record NestedChannel(string Channel, Seq<NestedTarget> Targets);

/// <summary>A role or member in a by-hand list, as the report names it, with the permissions to change.</summary>
public sealed record NestedTarget(string Name, Seq<DiscordPermission> Permissions);
