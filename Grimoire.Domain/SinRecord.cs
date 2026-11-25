// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Domain;

/// <summary>
///     A recorded sin as the database holds it now: its newest reason, and its pardon if it has one (spec 3.6, SIN-2).
///     Only built from a row, so a sin exists only with its id (DD-4). Holds what the query returned, with no EF
///     navigations (DD-11). Named apart from the EF <see cref="Sin" /> entity, which unported readers still use.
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
///     Q8b: who pardoned it and when are the first pardon's and never change; the reason is the newest one. A legacy
///     pardon may have none (spec 2.3, OQ-1).
/// </summary>
public sealed record SinPardon(ModeratorId By, DateTimeOffset At, Option<ModerationReason> Reason);
