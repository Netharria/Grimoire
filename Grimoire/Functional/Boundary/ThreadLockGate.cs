// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Diagnostics.Contracts;
using DSharpPlus.Entities;
using Grimoire.Features.Moderation.Lock;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Functional.Boundary;

/// <summary>What a command does when a thread lock may apply to its invoker.</summary>
public closed record LockedCall
{
    /// <summary>Runs, replying with <paramref name="Privacy" />.</summary>
    public sealed record Run(Privacy Privacy) : LockedCall;

    /// <summary>Doesn't run and doesn't answer.</summary>
    public sealed record Silent : LockedCall;

    public LockedCall As() => this;
}

/// <summary>Whether a thread lock applies to a command's invoker. Never fails.</summary>
public static class ThreadLockGate<RT>
    where RT : Has<Eff<RT>, IThreadLockIO>,
        Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, IDiscordIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ILogIO>
{
    /// <summary>
    ///     True when a thread lock is in force in the invocation's channel and the invoker isn't spared by it; false
    ///     outside a guild and when either lookup fails.
    /// </summary>
    public static Eff<RT, bool> Applies(Invocation invocation) =>
        invocation.Guild.Match(
            guild => Boundary<RT>.Attempt(InThread(guild, invocation)).Map(Checked),
            () => Eff<RT, bool>.Pure(false)
        );

    private static bool Checked(Fin<bool> result) => result is Fin<bool>.Succ(true);

    private static Eff<RT, bool> InThread(GuildId guild, Invocation invocation) =>
        from enforced in ThreadLocks<RT>.Enforces(guild, invocation.Channel, invocation.CreatedAt)
        from applies in NotSpared(enforced, guild, invocation)
        select applies;

    private static Eff<RT, bool> NotSpared(bool enforced, GuildId guild, Invocation invocation) =>
        enforced
            ? Discord<RT>
                .PermissionsIn(guild, invocation.Channel, invocation.User)
                .Map(permissions => !ThreadLockRules.Exempt(permissions))
            : Eff<RT, bool>.Pure(false);
}

/// <summary>What a command does under a thread lock. Pure.</summary>
public static class ThreadLockGate
{
    /// <summary>
    ///     A command from a member a thread lock applies to: a slash command replies privately, a text command is
    ///     silent. Any other command runs as it would.
    /// </summary>
    [Pure]
    public static LockedCall Decide(bool lockApplies, InvocationKind kind, Privacy privacy) =>
        (lockApplies, kind) switch
        {
            (false, _) => new LockedCall.Run(privacy).As(),
            (true, InvocationKind.Slash) => new LockedCall.Run(Privacy.Private).As(),
            (true, InvocationKind.Text) => new LockedCall.Silent().As(),
            (true, _) => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
}
