// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using JetBrains.Annotations;

namespace Grimoire.Domain;

/// <summary>Where a saved message stands, from its history. Never stored.</summary>
public closed record MessageState
{
    /// <summary>
    ///     The state after every row, by time. The first delete is final: no later row revives the message or moves
    ///     its delete. Pure.
    /// </summary>
    [Pure]
    public static MessageState Of(Seq<MessageHistoryRow> history) =>
        history.OrderBy(row => row.At).Aggregate(new Live(None).As(), Next);

    private static MessageState Next(MessageState state, MessageHistoryRow row) =>
        (state, row) switch
        {
            (Deleted, _) => state,
            (Live, MessageHistoryRow.Created(_, var content)) => new Live(content),
            (Live, MessageHistoryRow.Edited(_, var content)) => new Live(content),
            (Live, MessageHistoryRow.Deleted(var at)) => new Deleted(at, None),
            (Live, MessageHistoryRow.DeletedByModerator(var at, var by)) => new Deleted(at, by),
        };

    /// <summary>The text versions in order, the first being the original: Created and Edited rows, by time. Pure.</summary>
    [Pure]
    public static Seq<(DateTimeOffset At, MessageContent Content)> Versions(
        Seq<MessageHistoryRow> history
    ) =>
        toSeq(history.OrderBy(row => row.At))
            .Choose(row =>
                row switch
                {
                    MessageHistoryRow.Created(var at, var content) => Some((at, content)),
                    MessageHistoryRow.Edited(var at, var content) => Some((at, content)),
                    MessageHistoryRow.Deleted or MessageHistoryRow.DeletedByModerator => None,
                }
            );

    /// <summary>Not deleted. The latest text from a Created or Edited row; None when it has no such row.</summary>
    public sealed record Live(Option<MessageContent> Content) : MessageState;

    /// <summary>Deleted. <paramref name="By" /> is the moderator or bot recorded as the deleter, if any.</summary>
    public sealed record Deleted(DateTimeOffset At, Option<ModeratorId> By) : MessageState;

    /// <summary>This case as a <see cref="MessageState" />.</summary>
    public MessageState As() => this;
}

/// <summary>One row of a message's history, as read: each kind with exactly the fields it has.</summary>
public closed record MessageHistoryRow(DateTimeOffset At)
{
    /// <summary>The message as first saved.</summary>
    public sealed record Created(DateTimeOffset At, MessageContent Content) : MessageHistoryRow(At);

    /// <summary>The message's text after an edit.</summary>
    public sealed record Edited(DateTimeOffset At, MessageContent Content) : MessageHistoryRow(At);

    /// <summary>A delete with no deleter recorded.</summary>
    public sealed record Deleted(DateTimeOffset At) : MessageHistoryRow(At);

    /// <summary>A delete by a moderator or the bot.</summary>
    public sealed record DeletedByModerator(DateTimeOffset At, ModeratorId By)
        : MessageHistoryRow(At);

    /// <summary>This case as a <see cref="MessageHistoryRow" />.</summary>
    public MessageHistoryRow As() => this;
}
