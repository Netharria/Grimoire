// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using JetBrains.Annotations;

namespace Grimoire.Data.Rows;

/// <summary>
///     A guild issue as kept for the guild's moderators, one row per guild and code. Written and read through Dapper;
///     the entity exists for the model and its migration.
/// </summary>
[UsedImplicitly]
public sealed record GuildIssueRow
{
    public required GuildId GuildId { get; init; }
    public required string Code { get; init; }
    public required string Summary { get; init; }
    public required string SuggestedFix { get; init; }

    /// <summary>How to check it again, as <c>jsonb</c>.</summary>
    public required string Check { get; init; }

    public required DateTimeOffset FirstSeen { get; init; }
    public required DateTimeOffset LastSeen { get; init; }
    public required int Count { get; init; }
}
