// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using JetBrains.Annotations;

namespace Grimoire.Domain;

[UsedImplicitly]
public sealed record CustomCommandUsage
{
    public required CustomCommandName Name { get; init; }
    public required GuildId GuildId { get; init; }
    public required UserId UserId { get; init; }
    public required DateTimeOffset UsedAt { get; init; }

    /// <summary>How many uses the row stands for: 1, or more for a row that folded older uses.</summary>
    public int Uses { get; init; } = 1;
}
