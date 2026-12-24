// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Migrations.Model;

/// <summary>An <c>XpHistory</c> row, one case per <c>Type</c>.</summary>
internal closed record XpHistoryEntry
{
    public required DateTimeOffset At { get; init; }
    public required UserId UserId { get; init; }
    public required GuildId GuildId { get; init; }

    /// <summary>The <c>Xp</c> column.</summary>
    public long RawXp { get; init; }
}

internal sealed record EarnedXp : XpHistoryEntry;

internal sealed record AwardedXp : XpHistoryEntry
{
    public required ModeratorId AwarderId { get; init; }
}

internal sealed record ReclaimedXp : XpHistoryEntry
{
    public ModeratorId? ModeratorId { get; init; }
}

internal sealed record MigratedXp : XpHistoryEntry;

internal sealed record CompactedXp : XpHistoryEntry;

/// <summary>When the leaderboard view was last refreshed: the table's one row, whose <c>Id</c> is always true.</summary>
internal sealed record LeaderboardRefresh
{
    public required bool Id { get; init; }
    public required DateTimeOffset RefreshedAt { get; init; }
}
