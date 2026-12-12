// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Settings.Domain;
using Grimoire.Settings.Domain.Documents;

namespace Grimoire.Settings.Services;

/// <summary>
///     Guild settings documents, cached. <c>Settings&lt;RT&gt;</c> is the API features use; the live implementation is
///     <c>LiveSettingsIO</c> in Grimoire.
/// </summary>
public interface ISettingsIO
{
    /// <summary>The latest version, or <c>T.Empty</c> when the guild has none. Cached for an hour.</summary>
    IO<T> Read<T>(GuildId guild) where T : class, ISettingsDocument<T>;

    /// <summary>
    ///     Applies <paramref name="change" /> to the latest version and stores the result as the next version, by
    ///     <paramref name="by" /> at <paramref name="at" />. Re-reads and re-applies after a lost race, up to three
    ///     times. Leaves the cache holding the latest version on every path that doesn't fail.
    /// </summary>
    IO<Write<R>> Update<T, R>(GuildId guild, ModeratorId by, DateTimeOffset at,
        Func<T, Fin<(T Document, R Result)>> change)
        where T : class, ISettingsDocument<T>;

    /// <summary>The newest <paramref name="limit" /> versions, newest first, and how many there are. Not cached.</summary>
    IO<SettingsHistory<T>> History<T>(GuildId guild, int limit) where T : class, ISettingsDocument<T>;
}
