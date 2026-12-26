// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Numerics;
using Grimoire.Features.Shared;
using Grimoire.Features.Shared.ChannelLocks;
using Grimoire.Functional.Discord;
using LanguageExt;

namespace Grimoire.Features.Moderation.Lock;

/// <summary>What only the lock commands and worker do with an overwrite and who may lock. Pure.</summary>
public static class LockRules
{
    /// <summary>The overwrite's lock bits, which the unlock puts back. Every other bit is left out.</summary>
    [Pure]
    public static CapturedOverwrite Capture(Overwrite current, DiscordPermissions lockSet) =>
        new(
            new PreviouslyAllowedPermissions(ToBits(current.Allowed & lockSet)),
            new PreviouslyDeniedPermissions(ToBits(current.Denied & lockSet))
        );

    /// <summary>
    ///     The stored form of a lock's bits, built from the flags. Bits from 63 up are left out, so the result fits a
    ///     <c>bigint</c>.
    /// </summary>
    [Pure]
    public static long ToBits(DiscordPermissions permissions) =>
        toSeq(permissions)
            .Fold(0L, (bits, permission) =>
                (int)permission < 63 ? bits | (1L << (int)permission) : bits
            );

    /// <summary>Already locked: setting it again would change nothing.</summary>
    [Pure]
    public static bool IsLocked(Overwrite current, DiscordPermissions lockSet) =>
        LockPermissions.Locked(current, lockSet) == current;

    /// <summary>Already as it was before the lock: nothing to restore.</summary>
    [Pure]
    public static bool IsRestored(
        Overwrite current,
        CapturedOverwrite before,
        DiscordPermissions lockSet
    ) => Restored(current, before, lockSet) == current;

    /// <summary>The lock set's bits back to what they were before the lock; every other bit as it is now.</summary>
    [Pure]
    public static Overwrite Restored(
        Overwrite current,
        CapturedOverwrite before,
        DiscordPermissions lockSet
    ) =>
        new(
            (current.Allowed & ~lockSet) | (before.AllowedPermissions & lockSet),
            (current.Denied & ~lockSet) | (before.DeniedPermissions & lockSet)
        );

    /// <summary>
    ///     Whether the moderator may lock or unlock the target: true with Administrator or Manage Messages in the
    ///     target channel itself.
    /// </summary>
    [Pure]
    public static bool ModeratorCan(DiscordPermissions inTarget) =>
        inTarget.HasPermission(DiscordPermission.Administrator)
        || inTarget.HasPermission(DiscordPermission.ManageMessages);

    /// <summary>
    ///     The bot's refusal: the missing-permission reply and the guild issue, naming the permission and what fixes
    ///     it: <c>/Diagnostics Fix</c> when it can, else what to grant by hand.
    /// </summary>
    [Pure]
    public static Forbidden BotRefusal(
        GuildId guild,
        ChannelSnapshot channel,
        DiscordPermission missing,
        Remedy remedy
    )
    {
        var name = PermissionNames.Of(missing);
        return new Forbidden(
            $"I can't lock or unlock <#{channel.Id.Value}>: I need **{name}** there. Fix: "
                + Remedies.Text(remedy, Some(channel), TextStyle.Markdown),
            new BotRefusal(guild, channel.Id, name, $"lock or unlock <#{channel.Id.Value}>")
        );
    }

    /// <summary>The moderator's refusal.</summary>
    [Pure]
    public static Forbidden ModeratorRefusal(ChannelId channel) =>
        new($"You need **Manage Messages** in <#{channel.Value}> to lock or unlock it.");

    /// <summary>
    ///     What fixes the bot's lack of <paramref name="missing" /> in the target: View Channel, Connect or Manage Roles
    ///     as <c>Remedies.ForBot</c> says; a lock bit only by hand, in the server or with Manage Permissions in the
    ///     target.
    /// </summary>
    [Pure]
    public static Remedy RemedyFor(
        LockTarget target,
        DiscordPermission missing,
        DiscordPermissions inTarget
    ) =>
        target is LockTarget.Channel channel
        && channel.LockSet.HasPermission(missing)
        && (missing is not DiscordPermission.Connect || inTarget.HasPermission(missing))
            ? new Remedy.GrantInServer(target.Snapshot.Id, missing)
            : Remedies.ForBot([(target.Snapshot, inTarget)]);
}

/// <summary>The lock bits of @everyone's overwrite from before a lock, as stored.</summary>
public readonly record struct CapturedOverwrite(
    PreviouslyAllowedPermissions Allowed,
    PreviouslyDeniedPermissions Denied
)
{
    public DiscordPermissions AllowedPermissions => new(new BigInteger(this.Allowed.Permissions));
    public DiscordPermissions DeniedPermissions => new(new BigInteger(this.Denied.Permissions));

    [Pure]
    public static CapturedOverwrite Of(ChannelLock channelLock) =>
        new(channelLock.PreviouslyAllowed, channelLock.PreviouslyDenied);
}
