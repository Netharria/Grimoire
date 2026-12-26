// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

namespace Grimoire.Migrations.Model;

/// <summary>A <c>Messages</c> row: a logged message.</summary>
internal sealed record Message
{
    public required MessageId Id { get; init; }
    public required ChannelId ChannelId { get; init; }
    public required UserId UserId { get; init; }
    public required GuildId GuildId { get; init; }
    public required DateTimeOffset CreatedTimestamp { get; init; }
    public MessageId? ReferencedMessageId { get; init; }

    /// <summary>The link when this message is the PluralKit proxy.</summary>
    public ProxiedMessageLink? ProxiedMessageLink { get; init; }

    /// <summary>The link when this message is the original that PluralKit replaced.</summary>
    public ProxiedMessageLink? OriginalMessageLink { get; init; }

    public ICollection<Attachment> Attachments { get; init; } = [];
    public ICollection<MessageHistoryEntry> MessageHistory { get; init; } = [];
    public ICollection<Reaction> Reactions { get; init; } = [];
}

/// <summary>A <c>ProxiedMessages</c> row: a PluralKit proxy and the original it replaced.</summary>
internal sealed record ProxiedMessageLink
{
    public required MessageId ProxyMessageId { get; init; }
    public Message? ProxyMessage { get; init; }
    public required MessageId OriginalMessageId { get; init; }
    public Message? OriginalMessage { get; init; }
    public required PluralKitSystemId SystemId { get; init; }
    public required PluralKitMemberId MemberId { get; init; }
}

/// <summary>An <c>Attachments</c> row.</summary>
internal sealed record Attachment
{
    public required AttachmentId Id { get; init; }
    public required MessageId MessageId { get; init; }
    public Message? Message { get; init; }
    public required AttachmentUrl AttachmentUrl { get; init; }
}

/// <summary>A <c>MessageHistory</c> row, one per kind of change.</summary>
internal closed record MessageHistoryEntry
{
    public required MessageId MessageId { get; init; }
    public required DateTimeOffset Timestamp { get; init; }
    public Message? Message { get; init; }
}

/// <summary>A history row that holds the message's text.</summary>
internal closed record MessageHistoryContentEntry : MessageHistoryEntry
{
    public required MessageContent Content { get; init; }
}

internal sealed record MessageCreatedEntry : MessageHistoryContentEntry;

internal sealed record MessageEditedEntry : MessageHistoryContentEntry;

internal sealed record MessageDeletedEntry : MessageHistoryEntry;

internal sealed record MessageDeletedByModeratorEntry : MessageHistoryEntry
{
    public required ModeratorId ModeratorId { get; init; }
}

/// <summary>A <c>Reactions</c> row: one member's reaction with one emoji, soft deleted.</summary>
internal sealed record Reaction
{
    public required MessageId MessageId { get; init; }
    public Message? Message { get; init; }
    public required UserId UserId { get; init; }
    public required GuildId GuildId { get; init; }
    public required ReactionEmoji Emoji { get; init; }
    public required DateTimeOffset ReactedAt { get; init; }
    public DateTimeOffset? RemovedAt { get; init; }
}
