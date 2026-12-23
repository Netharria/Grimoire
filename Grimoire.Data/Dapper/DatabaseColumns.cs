// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using System.Data;
using LanguageExt;

namespace Grimoire.Data.Dapper;

/// <summary>Column values that handlers can't cover (see <see cref="DapperTypeHandlers" />' remarks).</summary>
public static class DatabaseColumns
{
    /// <summary>Reads an actor column: <c>NULL</c> is the system, anything else a moderator.</summary>
    public static ModerationActor Actor(long? value) =>
        value is { } id
            ? new ModerationActor.Moderator(new ModeratorId(unchecked((ulong)id)))
            : new ModerationActor.System();

    /// <summary>The value an actor column stores.</summary>
    public static long? ActorColumn(ModerationActor actor) =>
        actor switch
        {
            ModerationActor.Moderator moderator => unchecked((long)moderator.Id.Value),
            ModerationActor.System => null,
        };

    /// <summary>An id array for <c>= ANY(@ids)</c>.</summary>
    public static long[] Ids(IEnumerable<GuildId> ids) =>
        ids.Select(id => unchecked((long)id.Value)).ToArray();

    /// <inheritdoc cref="Ids(IEnumerable{GuildId})" />
    public static long[] Ids(IEnumerable<UserId> ids) =>
        ids.Select(id => unchecked((long)id.Value)).ToArray();

    /// <inheritdoc cref="Ids(IEnumerable{GuildId})" />
    public static long[] Ids(IEnumerable<ChannelId> ids) =>
        ids.Select(id => unchecked((long)id.Value)).ToArray();

    /// <inheritdoc cref="Ids(IEnumerable{GuildId})" />
    public static long[] Ids(IEnumerable<MessageId> ids) =>
        ids.Select(id => unchecked((long)id.Value)).ToArray();

    /// <inheritdoc cref="Ids(IEnumerable{GuildId})" />
    public static long[] Ids(IEnumerable<RoleId> ids) =>
        ids.Select(id => unchecked((long)id.Value)).ToArray();

    /// <inheritdoc cref="Ids(IEnumerable{GuildId})" />
    public static long[] Ids(IEnumerable<SinId> ids) => ids.Select(id => id.Value).ToArray();
}
