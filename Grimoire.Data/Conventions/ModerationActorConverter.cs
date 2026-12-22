// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Grimoire.Data.Conventions;

/// <summary>
///     Stores a <see cref="ModerationActor" /> as the moderator's id in a <c>bigint</c> column, or <c>NULL</c> for the
///     bot itself. It converts nulls too: a <c>NULL</c> column reads back as a
///     <see cref="ModerationActor.System" /> actor. Its use of EF's internal <c>convertsNulls</c> raises warning
///     EF1001.
/// </summary>
internal sealed class ModerationActorConverter()
    : ValueConverter<ModerationActor, long?>(actor => ToColumn(actor), value => FromColumn(value), true)
{
    internal static long? ToColumn(ModerationActor actor)
        => actor switch
        {
            ModerationActor.Moderator moderator => unchecked((long)moderator.Id.Value),
            ModerationActor.System => null
        };

    internal static ModerationActor FromColumn(long? value)
        => value is { } id
            ? new ModerationActor.Moderator(new ModeratorId(unchecked((ulong)id)))
            : new ModerationActor.System();
}
