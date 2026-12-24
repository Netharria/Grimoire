// This file is part of the Grimoire Project.
//
// Copyright (c) Netharia 2021-Present.
//
// All rights reserved.
// Licensed under the AGPL-3.0 license. See LICENSE file in the project root for full license information.

using Grimoire.Functional.Discord;
using LanguageExt;

namespace Grimoire.Features.Logging.MessageLogging;

/// <summary>The claims, in memory. A claim is atomic, so two deletes never take the same unit.</summary>
public interface IDeleteClaimIO
{
    IO<Option<DeleteAuditEntry>> Claim(
        Seq<DeleteAuditEntry> candidates,
        ClaimRule rule,
        DateTimeOffset now
    );
}

public sealed class LiveDeleteClaimIO : IDeleteClaimIO
{
    private readonly Atom<DeleteClaimState> _state = Atom(DeleteClaimState.Empty);

    public IO<Option<DeleteAuditEntry>> Claim(
        Seq<DeleteAuditEntry> candidates,
        ClaimRule rule,
        DateTimeOffset now
    ) =>
        IO.lift(() =>
        {
            var claimed = Option<DeleteAuditEntry>.None;
            this._state.Swap(state =>
            {
                var (next, entry) = DeleteClaims.Claim(state, candidates, rule, now);
                claimed = entry;
                return next;
            });
            return claimed;
        });
}

/// <summary>The units claimed from each audit entry, and when the entry was last claimed from.</summary>
public sealed record DeleteClaimState(
    HashMap<AuditEntryId, (int Claimed, DateTimeOffset At)> Entries
)
{
    public static DeleteClaimState Empty { get; } =
        new(HashMap<AuditEntryId, (int, DateTimeOffset)>());

    public int ClaimedFrom(AuditEntryId entry) =>
        this.Entries.Find(entry).Map(found => found.Claimed).IfNone(0);
}

/// <summary>How deletes claim units of audit entries. Pure.</summary>
public static class DeleteClaims
{
    /// <summary>How old a message delete entry may be and still name a delete; claims are kept as long.</summary>
    public static readonly TimeSpan MessageWindow = TimeSpan.FromMinutes(10);

    /// <summary>How old a bulk delete entry may be.</summary>
    public static readonly TimeSpan BulkWindow = TimeSpan.FromMinutes(1);

    /// <summary>The message entries in the window for this author in this channel.</summary>
    [Pure]
    public static Seq<DeleteAuditEntry> ForAuthor(
        Seq<DeleteAuditEntry> entries,
        ChannelId channel,
        UserId author,
        DateTimeOffset now
    ) => InChannel(entries, channel, now).Filter(entry => entry.Author == Some(author));

    /// <summary>The message entries in the window in this channel, whoever they're about.</summary>
    [Pure]
    public static Seq<DeleteAuditEntry> InChannel(
        Seq<DeleteAuditEntry> entries,
        ChannelId channel,
        DateTimeOffset now
    ) =>
        entries.Filter(entry =>
            entry.Kind is DeleteAuditKind.Message
            && entry.Channel == channel
            && now - entry.At <= MessageWindow
        );

    /// <summary>The bulk entries in the window for this channel with this many messages.</summary>
    [Pure]
    public static Seq<DeleteAuditEntry> ForBulk(
        Seq<DeleteAuditEntry> entries,
        ChannelId channel,
        int count,
        DateTimeOffset now
    ) =>
        entries.Filter(entry =>
            entry.Kind is DeleteAuditKind.Bulk
            && entry.Channel == channel
            && entry.Count == count
            && now - entry.At <= BulkWindow
        );

    /// <summary>
    ///     Takes a unit (or, with <see cref="ClaimRule.Whole" />, every unit) from the candidate the rule picks.
    ///     Entries last claimed from more than <see cref="MessageWindow" /> ago are dropped first.
    /// </summary>
    [Pure]
    public static (DeleteClaimState State, Option<DeleteAuditEntry> Claimed) Claim(
        DeleteClaimState state,
        Seq<DeleteAuditEntry> candidates,
        ClaimRule rule,
        DateTimeOffset now
    )
    {
        var kept = new DeleteClaimState(
            state.Entries.Filter(entry => now - entry.At <= MessageWindow)
        );
        var newestFirst = toSeq(
            candidates
                .OrderByDescending(entry => entry.At)
                .ThenByDescending(entry => entry.Id.Value)
        );
        var left = newestFirst.Filter(entry => entry.Count > kept.ClaimedFrom(entry.Id));
        var chosen = rule switch
        {
            ClaimRule.Newest => left.Head,
            ClaimRule.OnlyOneLeft => left.Count == 1 ? left.Head : None,
            _ => newestFirst.Find(entry => kept.ClaimedFrom(entry.Id) == 0),
        };

        return chosen.Match(
            entry =>
                (
                    new DeleteClaimState(
                        kept.Entries.AddOrUpdate(
                            entry.Id,
                            (
                                rule is ClaimRule.Whole
                                    ? entry.Count
                                    : kept.ClaimedFrom(entry.Id) + 1,
                                now
                            )
                        )
                    ),
                    Some(entry)
                ),
            () => (kept, Option<DeleteAuditEntry>.None)
        );
    }
}

/// <summary>Which candidate a claim may take a unit from.</summary>
public enum ClaimRule
{
    /// <summary>The newest candidate with a unit left: one unit.</summary>
    Newest,

    /// <summary>One unit, only when exactly one candidate has a unit left.</summary>
    OnlyOneLeft,

    /// <summary>The newest candidate nothing was claimed from, all of it: a bulk delete is one act.</summary>
    Whole,
}
