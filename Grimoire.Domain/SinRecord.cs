// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Domain;

/// <summary>
///     A recorded sin as the database holds it now: its newest reason, and its pardon if it has one. Only built from a
///     row, so it always has its id. Holds what the query returned, with no EF navigations. The EF entity is
///     <see cref="Sin" />.
/// </summary>
public sealed record SinRecord(
    SinId Id,
    SinType Type,
    UserId User,
    GuildId Guild,
    ModerationActor Actor,
    DateTimeOffset At,
    Option<ModerationReason> Reason,
    Option<SinPardon> Pardon);

/// <summary>
///     A sin's pardon: who pardoned it and when are the first pardon's and never change; the reason is the newest one.
///     Some stored pardons have no reason.
/// </summary>
public sealed record SinPardon(ModeratorId By, DateTimeOffset At, Option<ModerationReason> Reason);
