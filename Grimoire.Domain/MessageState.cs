// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using JetBrains.Annotations;

namespace Grimoire.Domain;

/// <summary>The kinds of rows in a message's history.</summary>
public enum MessageHistoryKind
{
    Created,
    Edited,
    Deleted,
    DeletedByModerator
}

/// <summary>One row of a message's history, as read. <c>Content</c> is set on Created and Edited rows only.</summary>
public sealed record MessageHistoryRow(
    DateTimeOffset At,
    MessageHistoryKind Kind,
    Option<MessageContent> Content,
    Option<ModeratorId> Moderator);

/// <summary>Where a saved message stands, from its history. Never stored.</summary>
public abstract record MessageState
{
    private MessageState()
    {
    }

    /// <summary>
    ///     The state after every row, by time. The first delete is final: no later row revives the message or moves
    ///     its delete. Pure.
    /// </summary>
    [Pure]
    public static MessageState Of(Seq<MessageHistoryRow> history) =>
        history.OrderBy(row => row.At).Aggregate((MessageState)new Live(None), Next);

    /// <summary>The text versions in order, the first being the original: Created and Edited rows, by time. Pure.</summary>
    [Pure]
    public static Seq<(DateTimeOffset At, MessageContent Content)> Versions(Seq<MessageHistoryRow> history) =>
        toSeq(history.OrderBy(row => row.At))
            .Choose(row => row.Kind is MessageHistoryKind.Created or MessageHistoryKind.Edited
                ? row.Content.Map(content => (row.At, content))
                : None);

    private static MessageState Next(MessageState state, MessageHistoryRow row) =>
        state switch
        {
            Deleted => state,
            _ => row.Kind switch
            {
                MessageHistoryKind.Created or MessageHistoryKind.Edited => new Live(row.Content),
                MessageHistoryKind.Deleted => new Deleted(row.At, None),
                MessageHistoryKind.DeletedByModerator => new Deleted(row.At, row.Moderator),
                _ => state
            }
        };

    /// <summary>Not deleted. The latest text from a Created or Edited row; None when it has no such row.</summary>
    public sealed record Live(Option<MessageContent> Content) : MessageState;

    /// <summary>Deleted. <paramref name="By" /> is the moderator or bot recorded as the deleter, if any.</summary>
    public sealed record Deleted(DateTimeOffset At, Option<ModeratorId> By) : MessageState;
}
