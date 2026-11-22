// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Domain;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Grimoire.Data.Conventions;

/// <summary>
///     Stores a <see cref="ModerationActor" /> as the moderator's id in a <c>bigint</c> column (P-9, spec 2.3), or
///     <c>NULL</c> for the bot itself. <c>convertsNulls</c> is what lets a <c>NULL</c> column come back as a System
///     actor (KI-31); without it EF never calls the converter for a null and the actor reads back as null.
/// </summary>
/// <remarks>
///     <c>convertsNulls</c> is EF's internal API, hence warning EF1001 here. Only the unported EF readers of sins need
///     it (<c>/SinLog</c>, <c>/Publish</c>, <c>/UserInfo</c>, until 3.6); ported code reads the column through Dapper
///     and <c>DatabaseColumns.Actor</c>. Plan 4.2's EF 11 upgrade checks it still works (the KI-31 tests); Phase 5 drops
///     it when the converter moves into <c>Grimoire.Migrations</c>, where only the column type matters. Left
///     unsuppressed on purpose, as the reminder.
/// </remarks>
internal sealed class ModerationActorConverter()
    : ValueConverter<ModerationActor, long?>(actor => ToColumn(actor), value => FromColumn(value), convertsNulls: true)
{
    // Expression trees can't hold a switch, so the converter calls these instead.
    internal static long? ToColumn(ModerationActor actor)
        => actor switch
        {
            ModerationActor.Moderator moderator => unchecked((long)moderator.Id.Value),
            _ => null
        };

    internal static ModerationActor FromColumn(long? value)
        => value is { } id
            ? new ModerationActor.Moderator(new ModeratorId(unchecked((ulong)id)))
            : new ModerationActor.System();
}
