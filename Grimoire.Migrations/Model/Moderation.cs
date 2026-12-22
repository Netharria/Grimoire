// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Migrations.Model;

/// <summary>A <c>Sins</c> row.</summary>
internal sealed record Sin
{
    public SinId Id { get; init; }
    public required ModerationActor Actor { get; init; }
    public required DateTimeOffset SinOn { get; init; }
    public required SinType SinType { get; init; }
    public required UserId UserId { get; init; }
    public required GuildId GuildId { get; init; }
    public Pardon? Pardon { get; init; }
    public ICollection<PublishedMessage> PublishMessages { get; init; } = [];
    public ICollection<SinReasonHistory> ReasonHistory { get; init; } = [];
}

/// <summary>A <c>SinReasonHistory</c> row: one wording of a sin's reason.</summary>
internal sealed record SinReasonHistory
{
    public required SinId SinId { get; init; }
    public required ModerationReason Reason { get; init; }
    public required ModerationActor Actor { get; init; }
    public required DateTimeOffset SetAt { get; init; }
    public Sin? Sin { get; init; }
}

/// <summary>A <c>Pardons</c> row: one per pardoned sin.</summary>
internal sealed record Pardon
{
    public required SinId SinId { get; init; }
    public required ModeratorId ModeratorId { get; init; }
    public required DateTimeOffset SetAt { get; init; }
    public Sin? Sin { get; init; }
    public ICollection<PardonReasonHistory> ReasonHistory { get; init; } = [];
}

/// <summary>A <c>PardonReasonHistory</c> row: one wording of a pardon's reason.</summary>
internal sealed record PardonReasonHistory
{
    public required SinId SinId { get; init; }
    public required ModerationReason Reason { get; init; }
    public required ModeratorId ModeratorId { get; init; }
    public required DateTimeOffset SetAt { get; init; }
    public Pardon? Pardon { get; init; }
}

/// <summary>A <c>PublishedMessages</c> row: a message that published a sin.</summary>
internal sealed record PublishedMessage
{
    public required MessageId MessageId { get; init; }
    public required SinId SinId { get; init; }
    public Sin? Sin { get; init; }
    public required PublishType PublishType { get; init; }
}
