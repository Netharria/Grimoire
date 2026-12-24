// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Boundary;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Discord;
using Grimoire.Functional.Effects;
using Grimoire.Functional.Telemetry;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.CustomCommands.Use;

/// <summary>
///     Whether a custom command's role target may ping: only when the invoker could ping that role themselves. A user
///     target always may; <c>@everyone</c> never does.
/// </summary>
public static class CommandPing<RT>
    where RT : Has<Eff<RT>, IDiscordIO>, Has<Eff<RT>, ITelemetryIO>, Has<Eff<RT>, ILogIO>
{
    /// <summary>
    ///     The arguments, with <see cref="CommandArguments.RolePingAllowed" /> set when the invoker could ping the role,
    ///     and the root span tagged with the <see cref="PingKind" />. Never fails: a failed lookup leaves the role
    ///     unpinged.
    /// </summary>
    public static Eff<RT, CommandArguments> Checked(
        GuildId guild,
        ChannelId channel,
        UserId invoker,
        CommandArguments args
    ) =>
        args.Mention.Match(
            target => Checked(guild, channel, invoker, args, target),
            () => Tagged(args, PingKind.None)
        );

    private static Eff<RT, CommandArguments> Checked(
        GuildId guild,
        ChannelId channel,
        UserId invoker,
        CommandArguments args,
        MentionTarget target
    ) =>
        target switch
        {
            MentionTarget.User => Tagged(args, PingKind.User),
            MentionTarget.Role(var role) when role.Value == guild.Value => Tagged(
                args,
                PingKind.None
            ),
            MentionTarget.Role(var role) => RoleChecked(guild, channel, invoker, args, role),
        };

    private static Eff<RT, CommandArguments> RoleChecked(
        GuildId guild,
        ChannelId channel,
        UserId invoker,
        CommandArguments args,
        RoleId role
    ) =>
        from found in Boundary<RT>.Attempt(Discord<RT>.GetRole(guild, role))
        from permissions in Boundary<RT>.Attempt(Discord<RT>.PermissionsIn(guild, channel, invoker))
        from checkedArgs in Tagged(args, CommandPing.KindOf(found, permissions))
        select checkedArgs;

    private static Eff<RT, CommandArguments> Tagged(CommandArguments args, PingKind kind) =>
        Telemetry<RT>
            .Tag(Tags.Of((CommandPing.PingTag, CommandPing.Of(kind))))
            .Map(_ => args with { RolePingAllowed = kind is PingKind.Role });
}

/// <summary>The rule itself. Pure.</summary>
public static class CommandPing
{
    /// <summary>Whether the invoker could ping the role themselves.</summary>
    [Pure]
    public static bool Allows(RoleSnapshot role, DiscordPermissions invoker) =>
        role.IsMentionable
        || invoker.HasPermission(DiscordPermission.MentionEveryone)
        || invoker.HasPermission(DiscordPermission.Administrator);

    /// <summary>What happens to a role target, from the two lookups.</summary>
    [Pure]
    public static PingKind KindOf(Fin<RoleSnapshot> role, Fin<DiscordPermissions> invoker) =>
        (role, invoker) switch
        {
            (Fin<RoleSnapshot>.Succ(var found), Fin<DiscordPermissions>.Succ(var permissions)) =>
                Allows(found, permissions) ? PingKind.Role : PingKind.RoleShownOnly,
            _ => PingKind.RoleUnchecked,
        };

    public const string PingTag = "grimoire.custom_command.ping";

    [Pure]
    public static string Of(PingKind kind) =>
        kind switch
        {
            PingKind.None => "none",
            PingKind.User => "user",
            PingKind.Role => "role",
            PingKind.RoleShownOnly => "role_shown_only",
            PingKind.RoleUnchecked => "role_unchecked",
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
}

/// <summary>What a custom command's mention does.</summary>
public enum PingKind
{
    /// <summary>No mention, or the <c>@everyone</c> role, which never pings.</summary>
    None,

    /// <summary>A user, pinged.</summary>
    User,

    /// <summary>A role the invoker could ping, pinged.</summary>
    Role,

    /// <summary>A role the invoker couldn't ping: written in the message, not pinged.</summary>
    RoleShownOnly,

    /// <summary>A role whose lookup failed: written in the message, not pinged.</summary>
    RoleUnchecked,
}
