// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Discord;
using LanguageExt;

namespace Grimoire.Features.Moderation.SpamFilter;

/// <summary>Who the spam filter spares, whether it can mute, and how long for (spec 3.7). Pure.</summary>
public static class SpamRules
{
    /// <summary>
    ///     Staff aren't scored: guild-level Manage Channels or Administrator, or owning the server (SPAM-12). Manage
    ///     Messages doesn't exempt (SPAM-13), nor does Manage Channels in one channel only (SPAM-14).
    /// </summary>
    [Pure]
    public static bool Exempt(MemberSnapshot author, bool ownsTheGuild) =>
        ownsTheGuild
        || author.Permissions.HasPermission(DiscordPermission.ManageChannels)
        || author.Permissions.HasPermission(DiscordPermission.Administrator);

    /// <summary>
    ///     Whether the bot can give the mute role: Manage Roles (or Administrator) in the guild, and the role below its
    ///     top role (MOD-107). What <c>BotRank.CanGive</c> checks for a command, from the bot's snapshot alone, since an
    ///     event has no <c>ActingMembers</c>.
    /// </summary>
    [Pure]
    public static bool CanMute(MemberSnapshot bot, RoleSnapshot role) =>
        (bot.Permissions.HasPermission(DiscordPermission.ManageRoles)
         || bot.Permissions.HasPermission(DiscordPermission.Administrator))
        && role.Position < bot.TopRolePosition;
}

/// <summary>How long a spam mute lasts (spec 3.7, OQ-2; KI-63).</summary>
public static class SpamEscalation
{
    /// <summary>The mutes that count are those of the last day.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromDays(1);

    /// <summary>The longest a spam mute lasts: as long as the window that counts it (OQ-2).</summary>
    public static readonly ModerationDuration Cap = Trusted(DurationType.Days, 1);

    /// <summary>
    ///     How many of the member's recent mutes count: only those still <see cref="SinStanding.Active" />, so a
    ///     pardoned mute doesn't (DD-1). Manual mutes count as well as the spam filter's (OQ-2).
    /// </summary>
    [Pure]
    public static int Counted(Seq<SinRecord> mutes, AutoPardonWindow window, DateTimeOffset now) =>
        mutes.Count(mute => SinStanding.Of(mute, window, now).Counts);

    /// <summary>1 minute, doubled for each mute that counts, up to <see cref="Cap" />.</summary>
    [Pure]
    public static ModerationDuration Length(int counted) =>
        counted switch
        {
            <= 0 => Trusted(DurationType.Minutes, 1),
            // 2^10 minutes is 17 hours; 2^11 is past the cap, and shifting further would overflow.
            > 10 => Cap,
            _ => Trusted(DurationType.Minutes, 1 << counted)
        };

    private static ModerationDuration Trusted(DurationType unit, int amount) =>
        ModerationDuration.From(unit, amount).Match(
            Succ: duration => duration,
            Fail: _ => throw new UnreachableException($"{amount} {unit} is a valid duration."));
}
