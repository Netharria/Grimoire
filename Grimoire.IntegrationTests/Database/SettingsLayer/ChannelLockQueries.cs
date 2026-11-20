// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using LanguageExt;

namespace Grimoire.IntegrationTests.Database.SettingsLayer;

/// <summary>
///     Whether a channel is locked, for the lock tests. Production's <c>IsChannelLocked</c> went with its unread cache
///     entry (SET-7, spec 3.1), so this asks <c>GetActiveChannelLockAsync</c>: a lock in force, or <c>NotFound</c>.
/// </summary>
internal static class ChannelLockQueries
{
    internal static async Task<Fin<bool>> IsChannelLocked(this SettingsModule settings, ChannelId channelId,
        GuildId guildId, CancellationToken cancellationToken)
        => (await settings.GetActiveChannelLockAsync(channelId, guildId, cancellationToken)).Match(
            Succ: _ => Fin.Succ(true),
            Fail: error => error is NotFound ? Fin.Succ(false) : Fin.Fail<bool>(error));
}
