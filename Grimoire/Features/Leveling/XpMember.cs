// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Features.Leveling;

/// <summary>A member of a guild, as the XP ledger and cooldown key them.</summary>
public readonly record struct XpMember(GuildId Guild, UserId User);
