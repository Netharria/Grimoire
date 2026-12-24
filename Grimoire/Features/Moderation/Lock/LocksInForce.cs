// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Features.Shared.Messages;
using Grimoire.Functional.Capabilities;
using Grimoire.Functional.Effects;
using LanguageExt;
using LanguageExt.Traits;

namespace Grimoire.Features.Moderation.Lock;

/// <summary>Which lock is in force in a channel. Other modules read locks only through this.</summary>
public static class LocksInForce<RT>
    where RT : Has<Eff<RT>, IThreadLockIO>,
        Has<Eff<RT>, IDatabaseIO>,
        Has<Eff<RT>, ITelemetryIO>,
        Has<Eff<RT>, ITimeIO>,
        Has<Eff<RT>, ILogIO>
{
    /// <summary>The lock in force in the channel at <paramref name="now" />: a thread's, a channel's, or none.</summary>
    public static Eff<RT, ChannelLockKind> At(
        GuildId guild,
        ChannelId channel,
        DateTimeOffset now
    ) =>
        ThreadLocks<RT>
            .Enforces(guild, channel, now)
            .Bind(threadLocked =>
                threadLocked
                    ? Eff<RT, ChannelLockKind>.Pure(ChannelLockKind.Thread)
                    : Db<RT>
                        .QueryOptional<LockSql.ChannelLockRecord>(
                            LockSql.ChannelInForce(guild, channel)
                        )
                        .Map(found => found.IsSome ? ChannelLockKind.Channel : ChannelLockKind.None)
            );
}

/// <summary>Which lock is in force where a command runs.</summary>
public enum ChannelLockKind
{
    None,
    Thread,
    Channel,
}

/// <summary>Who a lock spares. Pure.</summary>
public static class LocksInForce
{
    /// <summary>
    ///     Whether a member with these permissions in the channel still posts under the lock: a thread lock spares
    ///     Manage Messages (or Administrator); a channel lock spares whoever can still send messages there.
    /// </summary>
    [Pure]
    public static bool Spares(ChannelLockKind lockOn, DiscordPermissions inChannel) =>
        lockOn switch
        {
            ChannelLockKind.None => true,
            ChannelLockKind.Thread => ThreadLockRules.Exempt(inChannel),
            ChannelLockKind.Channel => inChannel.HasPermission(DiscordPermission.SendMessages)
                || inChannel.HasPermission(DiscordPermission.Administrator),
            _ => throw new ArgumentOutOfRangeException(nameof(lockOn), lockOn, null),
        };
}

/// <summary>Who a thread lock spares, and how its author is tagged. Pure.</summary>
public static class ThreadLockRules
{
    /// <summary>Staff keep posting: Manage Messages (or Administrator) in the thread. A webhook is never spared.</summary>
    [Pure]
    public static bool Exempt(Poster poster, DiscordPermissions inThread) =>
        poster is Poster.Member && Exempt(inThread);

    /// <summary>Whether a member with these permissions in the thread keeps posting.</summary>
    [Pure]
    public static bool Exempt(DiscordPermissions inThread) =>
        inThread.HasPermission(DiscordPermission.ManageMessages)
        || inThread.HasPermission(DiscordPermission.Administrator);

    /// <summary>The <c>grimoire.thread_lock.author</c> tag.</summary>
    [Pure]
    public static string AuthorTag(Poster poster) => poster.Tag;
}
