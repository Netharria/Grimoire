// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Discord;
using LanguageExt;

namespace Grimoire.Features.Moderation.Purge;

/// <summary>Which messages Discord still bulk deletes. Pure.</summary>
public static class PurgeWindow
{
    /// <summary>Discord's limit: a bulk delete refuses a message this old or older.</summary>
    public static readonly TimeSpan BulkDeleteLimit = TimeSpan.FromDays(14);

    /// <summary>How far inside the limit a message must be to be purged.</summary>
    public static readonly TimeSpan Margin = TimeSpan.FromMinutes(5);

    /// <summary>A message created at or before this is left alone.</summary>
    [Pure]
    public static DateTimeOffset Cutoff(DateTimeOffset now) => now - BulkDeleteLimit + Margin;
}

/// <summary>
///     A purge's walk back through a channel, a page at a time, newest first. Pure: the action reads the page
///     <see cref="NextPage" /> names and hands it to <see cref="Step" /> until it stops.
/// </summary>
/// <param name="Found">The messages to delete, newest first.</param>
/// <param name="Scanned">The messages read, matched or not.</param>
/// <param name="Before">The oldest message read, or where the scan starts; the next page is older.</param>
public sealed record PurgeScan(
    PurgeTarget Target,
    PurgeCount Count,
    Seq<MessageId> Found,
    int Scanned,
    Option<MessageId> Before,
    Option<PurgeStop> Stop
)
{
    /// <summary>How many messages a user's purge reads at most.</summary>
    public const int UserScanLimit = 1000;

    /// <summary>
    ///     The page to read: before <see cref="Before" />, at most <see cref="PageSize" />; for everyone's messages, only
    ///     as many as are still needed. None once stopped.
    /// </summary>
    public Option<(Option<MessageId> Before, int Limit)> NextPage =>
        this.Stop.IsSome ? None : Some((this.Before, this.Limit));

    private int Limit =>
        this.Target is PurgeTarget.Everyone
            ? Math.Min(PageSize, this.Count.Value - this.Found.Count)
            : PageSize;

    /// <summary>The most messages one page holds.</summary>
    public const int PageSize = 100;

    /// <summary>A scan that starts before <paramref name="before" />, or at the newest message.</summary>
    [Pure]
    public static PurgeScan Start(PurgeTarget target, PurgeCount count, Option<MessageId> before) =>
        new(target, count, [], 0, before, None);

    /// <summary>
    ///     The scan after reading <paramref name="page" />, which is newest first. It stops at the first message at or
    ///     before <paramref name="cutoff" />, once it has found <see cref="Count" />, once a user's purge has read
    ///     <see cref="UserScanLimit" />, or at a page shorter than it asked for. A stopped scan is returned as it is.
    /// </summary>
    [Pure]
    public static PurgeScan Step(PurgeScan scan, Seq<MessageSnapshot> page, DateTimeOffset cutoff)
    {
        if (scan.Stop.IsSome)
            return scan;

        var read = page.Fold(scan, (state, message) =>
            state.Stop.IsSome ? state : state.Read(message, cutoff)
        );
        return read.Stop.IsNone && page.Count < scan.Limit
            ? read with
            {
                Stop = PurgeStop.End,
            }
            : read;
    }

    private PurgeScan Read(MessageSnapshot message, DateTimeOffset cutoff)
    {
        if (message.CreatedAt <= cutoff)
            return this with { Stop = PurgeStop.Age };

        var found = this.Target.Matches(message) ? this.Found.Add(message.Id) : this.Found;
        var scanned = this.Scanned + 1;
        var stop =
            found.Count >= this.Count.Value ? Some(PurgeStop.Count)
            : this.Target is PurgeTarget.Author && scanned >= UserScanLimit
                ? Some(PurgeStop.ScanLimit)
            : None;
        return this with { Found = found, Scanned = scanned, Before = message.Id, Stop = stop };
    }
}

/// <summary>Whose messages a purge deletes.</summary>
public closed record PurgeTarget
{
    /// <summary>Whether the purge deletes the message.</summary>
    [Pure]
    public abstract bool Matches(MessageSnapshot message);

    /// <summary>Anyone's.</summary>
    public sealed record Everyone : PurgeTarget
    {
        public override bool Matches(MessageSnapshot message) => true;
    }

    /// <summary>One user's, by id: a webhook's message is the webhook's, not its member's.</summary>
    public sealed record Author(UserSnapshot User) : PurgeTarget
    {
        public override bool Matches(MessageSnapshot message) => message.Author == this.User.Id;
    }

    /// <summary>This case as a <see cref="PurgeTarget" />.</summary>
    public PurgeTarget As() => this;
}

/// <summary>Why a scan ended.</summary>
public enum PurgeStop
{
    /// <summary>It found as many as asked.</summary>
    Count,

    /// <summary>The channel had no more messages.</summary>
    End,

    /// <summary>It reached a message at or before the cut-off; every message after it is older.</summary>
    Age,

    /// <summary>A user's purge read <see cref="PurgeScan.UserScanLimit" /> messages.</summary>
    ScanLimit,
}

/// <summary>How many messages a purge deletes at most: 1 to 1000.</summary>
public readonly record struct PurgeCount
{
    [Pure]
    public static Validation<Error, PurgeCount> Of(int count) =>
        count is >= 1 and <= Max
            ? Success<Error, PurgeCount>(new PurgeCount(count))
            : Fail<Error, PurgeCount>(new Invalid(OutOfRange));

    private PurgeCount(int value)
    {
        this.Value = value;
    }

    public int Value { get; }

    public const int Max = 1000;
    public const string OutOfRange = "Purge between 1 and 1000 messages.";
}

/// <summary>How a purge's messages are split into delete requests. Pure.</summary>
public static class PurgeBatches
{
    /// <summary>
    ///     The messages, newest first, in batches of <see cref="BulkLimit" />, with <paramref name="commandMessage" />
    ///     (the text command's own message, newer than all of them) at the front of the first. A batch of one is a
    ///     <see cref="PurgeBatch.Single" />.
    /// </summary>
    [Pure]
    public static Seq<PurgeBatch> Of(Seq<MessageId> found, Option<MessageId> commandMessage) =>
        toSeq(
            (commandMessage.ToSeq() + found)
                .Chunk(BulkLimit)
                .Select(chunk =>
                    chunk.Length == 1
                        ? new PurgeBatch.Single(chunk[0]).As()
                        : new PurgeBatch.Bulk(toSeq(chunk)).As()
                )
        );

    /// <summary>The most messages one bulk delete takes.</summary>
    public const int BulkLimit = 100;

    /// <summary>How many of the batch's messages the purge counts: all but the command's own.</summary>
    [Pure]
    public static int Counted(PurgeBatch batch, Option<MessageId> commandMessage) =>
        batch.Messages.Count(message => commandMessage != Some(message));
}

/// <summary>One delete request of a purge.</summary>
public closed record PurgeBatch
{
    /// <summary>The batch's messages, newest first.</summary>
    public abstract Seq<MessageId> Messages { get; }

    /// <summary>One message, through the single delete: Discord's bulk delete takes 2 to 100.</summary>
    public sealed record Single(MessageId Message) : PurgeBatch
    {
        public override Seq<MessageId> Messages => [this.Message];
    }

    /// <summary>2 to 100 messages in one bulk delete.</summary>
    public sealed record Bulk(Seq<MessageId> Ids) : PurgeBatch
    {
        public override Seq<MessageId> Messages => this.Ids;
    }

    /// <summary>This case as a <see cref="PurgeBatch" />.</summary>
    public PurgeBatch As() => this;
}
